using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using HollowHours.Game;
using HollowHours.Net;
using HollowHours.Player;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.AI;

namespace HollowHours.Trials.Vending
{
    /// <summary>
    /// Automated Vending test driver (-hh-vd-scenario, tools/vending_smoke.py). Added to the LOCAL player by VendingTrial.
    /// Walks with the real input path (InputHub.Simulation → PlayerMotor), buys through the machine panel (VendingUI: select + Buy twice),
    /// takes cans with the tray interactable, reads them in the inspect view, cranks the vent, and logs "[HH][vdbot] CHECK name PASS|FAIL".
    ///   clear: buys the whole order (checks every printed clue resolves to exactly the next target)        → expects CLEAR
    ///   fail:  wrong can → gas → haze; vent; stands in a fresh cloud until downed; then waits for the end → expects FAIL
    ///   coop:  2+ players, each buys the steps t where t % players == its rank; checks the starter fragments are split → expects CLEAR
    /// </summary>
    public class VendingBot : MonoBehaviour
    {
        VendingTrial _t;
        PlayerNetSync _me;
        PlayerVitals _vit;
        PlayerMotor _motor;
        SimulatedInput _sim;
        string _scn;
        readonly NavMeshPath _path = new NavMeshPath();
        readonly List<VCan> _held = new List<VCan>();
        int _fails;

        void Log(string m) => NetLog.Event("vdbot", $"client{(_me != null ? _me.OwnerClientId : 0)} {m}");
        void Check(string name, bool ok, string detail = "") { if (!ok) _fails++; Log($"CHECK {name} {(ok ? "PASS" : "FAIL")} {detail}"); }

        IEnumerator Start()
        {
            _me = GetComponent<PlayerNetSync>();
            _vit = GetComponent<PlayerVitals>();
            _motor = GetComponent<PlayerMotor>();
            _scn = VendingArgs.Scenario;
            _sim = new SimulatedInput();
            InputHub.Simulation = _sim;
            _t = VendingTrial.Instance;
            float w = 0;
            while ((_t == null || !_t.Ready) && w < 25f) { _t = VendingTrial.Instance; w += Time.deltaTime; yield return null; }
            if (_t == null) { Log("no VendingTrial — quitting"); Quit(3); yield break; }
            StartCoroutine(WatchResult());
            StartCoroutine(Watchdog());
            Log($"start scenario={_scn} slot={_me.Slot.Value} players={PlayerNetSync.All.Count} seed={_t.Puzzle.Seed} N={_t.N} variant={_t.Variant}");
            while (_t.PhaseP == VendingTrial.P.Wake) yield return null;
            yield return new WaitForSeconds(0.6f);
            yield return Shot("room_start");
            CheckStarter();
            switch (_scn)
            {
                case "fail": yield return FailRun(); break;
                case "coop": yield return ClearRun(true); break;
                default: yield return ClearRun(false); break;
            }
            Log($"scenario done fails={_fails}");
        }

        // ------------------------------------------------------------------ checks
        void CheckStarter()
        {
            var pz = _t.Puzzle;
            _t.HeldBy(_me.OwnerClientId, _held);
            Check("starter_can", _held.Count == 1 && _held[0].Kind == CanKind.Starter, $"held={_held.Count}");
            if (_held.Count == 0) return;
            var frag = _t.ClueOn(_held[0]);
            int frags = pz.StarterFragments.Length;
            var cand = pz.Candidates(frag, 0);
            if (frags == 1) Check("starter_unique", cand.Count == 1 && cand[0] == pz.Steps[0].Target, $"candidates={cand.Count}");
            else Check("starter_fragment_ambiguous", cand.Count >= 2, $"fragment {_held[0].Ord}/{frags} matches {cand.Count} slots");
            if (frags > 1)
            {
                var seen = new HashSet<int>();
                for (int i = 0; i < _t.CanCount; i++) { var c = _t.CanAt(i); if (c.Kind == CanKind.Starter) seen.Add(c.Ord); }
                Check("starter_all_fragments_dealt", seen.Count == Math.Min(frags, PlayerNetSync.All.Count), $"fragments in hands={seen.Count}/{frags} players={PlayerNetSync.All.Count}");
            }
        }

        // ------------------------------------------------------------------ clear
        IEnumerator ClearRun(bool coop)
        {
            var pz = _t.Puzzle;
            int players = Mathf.Max(1, PlayerNetSync.All.Count);
            int rank = 0;
            if (coop) { var all = new List<PlayerNetSync>(PlayerNetSync.All); all.Sort((a, b) => a.Slot.Value.CompareTo(b.Slot.Value)); rank = all.IndexOf(_me); }
            bool checkedReturn = false;
            for (int t = 0; t < pz.N; t++)
            {
                if (coop && t % players != rank)
                {
                    float wt = 0;
                    while (_t.StepDone <= t && wt < 120f && !_t.Finished) { wt += Time.deltaTime; Move(Vector3.zero); yield return null; }
                    if (coop) { _t.HeldBy(_me.OwnerClientId, _held); }
                    continue;
                }
                while (coop && _t.StepDone < t && !_t.Finished) { Move(Vector3.zero); yield return null; }
                if (_t.Finished) yield break;
                // the clue for step t is on can t (or the starters): the bot checks it resolves to exactly the target
                var clue = t == 0 ? null : pz.Steps[t].Clue;
                if (clue != null)
                {
                    var cand = pz.Candidates(clue, t);
                    Check($"clue_{t + 1}_unique", cand.Count == 1 && cand[0] == pz.Steps[t].Target, $"candidates={cand.Count}");
                }
                var slot = pz.Target(t);
                var m = _t.world.Machine(slot.Machine);
                yield return GoTo(m.StandPoint, 0.35f, 40f);
                if (!checkedReturn && (pz.HiddenCoinMask & (1 << slot.Machine)) != 0)
                {
                    int before = _t.Coins;
                    VendingUI.Instance?.OpenMachine(slot.Machine);
                    _t.RequestCheckReturn(slot.Machine);
                    yield return WaitFor(() => _t.ReturnChecked(slot.Machine), 3f);
                    Check("coin_return_found", _t.Coins == before + 1, $"coins {before}->{_t.Coins}");
                    checkedReturn = true;
                    VendingUI.Instance?.CloseAll();
                }
                // make room in the hands (keep the newest can)
                _t.HeldBy(_me.OwnerClientId, _held);
                if (_held.Count >= _t.C.cansPerPlayer) { _t.RequestDrop(_held[0].Id); yield return WaitFor(() => { _t.HeldBy(_me.OwnerClientId, _held); return _held.Count < _t.C.cansPerPlayer; }, 3f); }
                int coins = _t.Coins;
                VendingUI.Instance?.OpenMachine(slot.Machine);
                yield return new WaitForSeconds(0.4f);
                if (t == 0) yield return Shot("machine_panel");
                VendingUI.Instance?.PressBuyTwice(slot.Pos);
                yield return WaitFor(() => _t.StepDone > t, 4f);
                Check($"buy_{t + 1}", _t.StepDone == t + 1 && _t.Coins == coins - slot.Price, $"step={_t.StepDone} coins {coins}->{_t.Coins} price={slot.Price}");
                yield return WaitFor(() => _t.TrayTakeable(slot.Machine) || _t.PhaseP == VendingTrial.P.Clearing, 4f);
                if (t == pz.N - 1) break;
                var tray = m.GetComponentInChildren<VendingTrayTake>();
                yield return Hold(tray, _t.C.takeHoldSeconds + 0.1f);
                yield return WaitFor(() => { _t.HeldBy(_me.OwnerClientId, _held); return _held.Exists(c => c.Kind == CanKind.Correct && c.Ord == t + 1); }, 3f);
                var mine = _held.Find(c => c.Kind == CanKind.Correct && c.Ord == t + 1);
                Check($"take_{t + 1}", mine.Id != 0, $"held={_held.Count}");
                if (mine.Id != 0)
                {
                    VendingUI.Instance?.OpenInspect(mine.Id);
                    yield return new WaitForSeconds(0.5f);
                    if (t == 0) yield return Shot("can_inspect");
                    var printed = _t.ClueOn(mine);
                    Check($"can_{t + 1}_carries_next_clue", printed != null && t + 1 < pz.N && ReferenceEquals(printed, pz.Steps[t + 1].Clue), "");
                    VendingUI.Instance?.CloseAll();
                }
            }
            yield return WaitFor(() => _t.Finished, 20f);
        }

        // ------------------------------------------------------------------ fail
        IEnumerator FailRun()
        {
            var pz = _t.Puzzle;
            // 1) a wrong can at the target's neighbour machine
            int target = pz.Steps[0].Target;
            int m1 = (pz.Slots[target].Machine + 1) % 9;
            int haze0 = _t.Haze;
            yield return BuyWrong(m1, target);
            Check("wrong_can_gas", _t.GasCount >= 1 && _t.Haze == haze0 + 1 && _t.StepDone == 0, $"gas={_t.GasCount} haze={_t.Haze} step={_t.StepDone}");
            yield return Shot("gas_cloud");
            // 2) get out of the cloud, buy a second wrong can elsewhere → haze 2
            int m2 = (m1 + 4) % 9; if (m2 == pz.Slots[target].Machine) m2 = (m2 + 1) % 9;
            yield return BuyWrong(m2, target);
            Check("haze_rises", _t.Haze >= 2, $"haze={_t.Haze}");
            // 3) vent
            var w = _t.world;
            if (w.vent != null)
            {
                yield return GoTo(w.vent.position + w.vent.forward * 0.7f, 0.3f, 40f);
                var crank = w.vent.GetComponentInChildren<VendingVentCrank>();
                int hz = _t.Haze;
                yield return WaitFor(() => _t.VentReady, 45f);
                yield return Hold(crank, _t.C.ventHoldSeconds + 0.1f);
                yield return WaitFor(() => _t.FansOn, 3f);
                Check("vent_runs", _t.FansOn && _t.Haze == hz - 1, $"fans={_t.FansOn} haze {hz}->{_t.Haze}");
            }
            // 4) a third wrong can; stand in the flap's cloud until downed
            yield return WaitFor(() => !_t.FansOn, 20f);
            int m3 = (m2 + 2) % 9; if (m3 == pz.Slots[target].Machine) m3 = (m3 + 1) % 9;
            if (_t.Coins >= 1) yield return BuyWrong(m3, target, stay: true);
            float tt = 0;
            while (_vit.IsAlive && tt < 20f) { tt += Time.deltaTime; Move(Vector3.zero); yield return null; }
            Check("gas_downs", !_vit.IsAlive, $"state={_vit.State} cause={_vit.Cause}");
            yield return Shot("downed_in_gas");
            yield return WaitFor(() => _t.Finished, 200f);
        }

        IEnumerator BuyWrong(int m, int target, bool stay = false)
        {
            var pz = _t.Puzzle;
            int pos = 0;
            for (int k = 0; k < 4; k++) if (m * 4 + k != target && pz.Slots[m * 4 + k].Price <= _t.Coins) { pos = k; break; }
            var vm = _t.world.Machine(m);
            yield return GoTo(vm.StandPoint, 0.35f, 40f);
            yield return WaitFor(() => !_t.MachineBusy(m), 30f);
            int gas = _t.GasCount, haze = _t.Haze;
            VendingUI.Instance?.OpenMachine(m);
            yield return new WaitForSeconds(0.3f);
            VendingUI.Instance?.PressBuyTwice(pos);
            yield return WaitFor(() => _t.Haze > haze || _t.GasCount > gas, 5f);
            if (!stay)
            {
                // walk out of the cloud, back toward the room centre
                var away = vm.Front + vm.transform.forward * (_t.C.gasRadius + 1.8f);
                yield return GoTo(away, 0.4f, 20f);
            }
        }

        // ------------------------------------------------------------------ helpers
        IEnumerator WaitFor(Func<bool> cond, float timeout)
        {
            float t = 0;
            while (!cond() && t < timeout) { t += Time.deltaTime; Move(Vector3.zero); yield return null; }
        }

        IEnumerator Hold(HollowHours.Core.IInteractable it, float seconds)
        {
            if (it == null) { Log("hold: no interactable"); yield break; }
            if (!it.CanInteract(gameObject)) { Log($"hold: '{it.Prompt}' not usable"); yield break; }
            it.OnHold(gameObject, true);
            float t = 0;
            while (t < seconds)
            {
                Move(Vector3.zero);
                if (!it.CanInteract(gameObject) || !_vit.IsAlive) { it.OnHold(gameObject, false); yield break; }
                t += Time.deltaTime;
                yield return null;
            }
            it.Interact(gameObject);
            it.OnHold(gameObject, false);
        }

        IEnumerator GoTo(Vector3 goal, float stop, float timeout)
        {
            float t = 0, repath = 0, stuckT = 0;
            var corners = new List<Vector3>();
            int ci = 0;
            Vector3 last = transform.position;
            while (t < timeout && _vit.IsAlive)
            {
                var p = transform.position;
                var dg = goal - p;
                if (new Vector2(dg.x, dg.z).magnitude < stop) break;
                repath -= Time.deltaTime;
                if (repath <= 0f)
                {
                    repath = 2f; corners.Clear(); ci = 0;
                    if (NavMesh.SamplePosition(p, out var a, 2f, NavMesh.AllAreas) && NavMesh.SamplePosition(goal, out var b, 2f, NavMesh.AllAreas)
                        && NavMesh.CalculatePath(a.position, b.position, NavMesh.AllAreas, _path) && _path.status != NavMeshPathStatus.PathInvalid)
                        for (int i = 1; i < _path.corners.Length; i++) corners.Add(_path.corners[i]);
                    corners.Add(goal);
                }
                while (ci < corners.Count - 1) { var dc = corners[ci] - p; if (new Vector2(dc.x, dc.z).magnitude < 0.4f) ci++; else break; }
                var dir = corners[Mathf.Min(ci, corners.Count - 1)] - p; dir.y = 0;
                Move(dir.sqrMagnitude > 1e-4f ? dir.normalized : Vector3.zero);
                stuckT += Time.deltaTime;
                if (stuckT > 1.5f)
                {
                    if ((p - last).magnitude < 0.15f) { repath = 0f; Move(Quaternion.Euler(0, 90, 0) * dir.normalized); }
                    stuckT = 0; last = p;
                }
                t += Time.deltaTime;
                yield return null;
            }
            Move(Vector3.zero);
            var d = goal - transform.position; d.y = 0;
            if (d.magnitude > stop + 0.6f) Log($"goto: stopped {d.magnitude:0.0} m short of {goal}");
        }

        void Move(Vector3 worldDir)
        {
            Vector2 m = Vector2.zero;
            if (worldDir.sqrMagnitude > 1e-4f)
            {
                float yaw = _motor != null ? _motor.ViewYaw : 0f;
                var local = Quaternion.Inverse(Quaternion.Euler(0f, yaw, 0f)) * worldDir.normalized;
                m = new Vector2(local.x, local.z) * 0.95f;
            }
            _sim.Move = m;
            _sim.Sprint = false;
        }

        IEnumerator Shot(string name)
        {
            if (string.IsNullOrEmpty(VendingArgs.ShotsDir) || Application.isBatchMode) yield break;
            Directory.CreateDirectory(VendingArgs.ShotsDir);
            yield return new WaitForEndOfFrame();
            var path = Path.Combine(VendingArgs.ShotsDir, $"vd_{name}_c{_me.OwnerClientId}.png");
            ScreenCapture.CaptureScreenshot(path);
            Log($"screenshot {path}");
            yield return null;
        }

        IEnumerator WatchResult()
        {
            while (_t != null && !_t.Finished) yield return null;
            if (_t == null) yield break;
            Log($"RESULT {_t.State} elapsed={TrialController.Clock(_t.Elapsed)} step={_t.StepDone}/{_t.N} coins={_t.Coins} wrong={_t.WrongCans} haze={_t.Haze} myState={_vit.State} checksFailed={_fails}");
            yield return new WaitForSeconds(NetworkManager.Singleton != null && NetworkManager.Singleton.IsHost ? 6f : 4f);
            Quit(_t.State == TrialController.TrialState.Cleared ? 0 : 2);
        }

        IEnumerator Watchdog()
        {
            yield return new WaitForSeconds(900f);
            Log("watchdog: no result after 900 s");
            Quit(4);
        }

        void Quit(int code)
        {
            Log($"quitting (code {code})");
            Application.Quit(code);
        }
    }
}
