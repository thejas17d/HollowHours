using System.Collections;
using System.Collections.Generic;
using System.Linq;
using HollowHours.Game;
using HollowHours.Net;
using Unity.Netcode;
using UnityEngine;

namespace HollowHours.Trials.Ledger
{
    /// <summary>
    /// Scripted test player for tools/ledger_smoke.py (only with -hh-bot). Replaces loop's generic NetBot on the local player.
    /// It plays through the same client API a person uses (LocalWrite / LocalChat / LocalExamine / LocalPin, revive RPCs) and
    /// knows only what this client was sent (LedgerClient) — it is a fair player, not a server peek.
    /// Scenarios (-hh-scenario): clear · liar · caught · fail · solo   (see docs/trials/LEDGER.md §9)
    /// </summary>
    public class LedgerBot : MonoBehaviour
    {
        LedgerTrial _t;
        PlayerNetSync _me;
        PlayerVitals _vit;
        string _scn;
        bool _done;
        int _myTruth = -1;          // from a paper that settles my own debt
        bool _liarRole, _caughtOnce, _searchDone;
        int _liedTo = -1, _lieGap;
        object _sim; Component _motor;
        System.Reflection.FieldInfo _simMove, _hubSim;
        System.Reflection.PropertyInfo _viewYaw;

        public static void Ensure(LedgerTrial t)
        {
            var me = PlayerNetSync.Local;
            if (me == null || me.GetComponent<LedgerBot>() != null) return;
            var nb = me.GetComponent<NetBot>();
            if (nb != null) Destroy(nb); // loop's generic bot would free-roam and quit outside the Last Train
            var b = me.gameObject.AddComponent<LedgerBot>();
            b._t = t;
        }

        void Log(string m) => NetLog.Event("ledgerbot", $"client{(_me != null ? _me.OwnerClientId : 0)} {m}");

        IEnumerator Start()
        {
            _me = GetComponent<PlayerNetSync>();
            _vit = GetComponent<PlayerVitals>();
            _scn = string.IsNullOrEmpty(NetLaunchArgs.Scenario) || NetLaunchArgs.Scenario == "full" ? "clear" : NetLaunchArgs.Scenario;
            yield return null; // let NetBot.OnDestroy release InputHub.Simulation first
            SetupSimulation();
            StartCoroutine(WatchResult());
            while (!LedgerClient.HasPrivate && !_t.Finished) { if (LedgerClient.Roster.Count > 0 && LedgerClient.MyIndex < 0) { Log("onlooker"); yield break; } yield return null; }
            Log($"start scenario={_scn} index={LedgerClient.MyIndex} players={LedgerClient.Roster.Count} variant={_t.Variant}");
            if (Shots) yield return UiTour();
            while (_t.PhaseP == LedgerTrial.P.Intro) yield return null;
            int me = LedgerClient.MyIndex;
            _liarRole = (_scn == "liar" || _scn == "caught") && me == 1 && LedgerClient.Roster.Count(r => !r.Npc) >= 3;
            yield return Play();
        }

        // ================================================================== the run
        IEnumerator Play()
        {
            int lastRound = -1;
            while (!_t.Finished && !_done)
            {
                if (_t.PhaseP != LedgerTrial.P.Inquiry && _t.PhaseP != LedgerTrial.P.Closing) { yield return null; continue; }
                if (_t.Round != lastRound)
                {
                    lastRound = _t.Round;
                    Log($"round {lastRound + 1}");
                    yield return Round(lastRound);
                }
                yield return null;
            }
        }

        IEnumerator Round(int round)
        {
            // 1) revive anyone the ledger collected (a co-op table looks after its own)
            yield return ReviveDowned(round);
            if (!_vit.IsAlive) { yield return WaitUntilAliveOrNewRound(round); if (!_vit.IsAlive) yield break; }

            // 2) speak: tell my ward what my copy says (the liar shades it)
            if (round == 0)
            {
                int ward = LedgerClient.Ward, say = LedgerClient.WardDebt;
                if (_liarRole)
                {
                    int decoy = LedgerClient.WardA == LedgerClient.WardDebt ? LedgerClient.WardB : LedgerClient.WardA;
                    if (decoy < say) { _liedTo = ward; _lieGap = say - decoy; say = decoy; Log($"LIE: telling {LedgerClient.NameOf(ward)} {decoy} instead of the copy's figure (gap {_lieGap})"); }
                }
                _t.LocalChat(ChatKind.DebtClaim, ward, say, 0);
                yield return new WaitForSeconds(0.6f);
                _t.LocalChat(ChatKind.Readings, -1, LedgerClient.ReadA, LedgerClient.ReadB);
            }

            // 3) learn my own figure: a claim from whoever holds my copy (wait for it a little)
            float wait = 0f;
            while (ClaimedMine() < 0 && wait < 12f && Acting(round)) { wait += Time.deltaTime; yield return null; }
            if (round == 0 && (_scn == "caught" || _scn == "solo") && !_liarRole) yield return Search();

            // 4) write and ring
            if (!Acting(round)) yield break;
            int line = DecideLine(round);
            yield return GoTo(_t, LedgerRoom.Instance?.Desk, 1.2f);
            _t.LocalWrite(line);
            Log($"wrote line (round {round + 1}){(_liarRole && !_caughtOnce ? " [over-declared]" : "")}");
            yield return new WaitForSeconds(0.5f);

            // everyone on their feet first — a downed player's stale line would sink the count
            float hold = 0f;
            while (Acting(round) && AnyRevivableDown() && hold < 14f) { hold += Time.deltaTime; yield return null; }
            if (!Acting(round)) yield break;
            yield return GoTo(_t, LedgerRoom.Instance?.Bell, 1.0f);
            _t.LocalBell(true);
            Log($"rang the bell (round {round + 1})");
            if (round == 0 && _scn == "clear") _t.LocalChat(ChatKind.Close, -1, 0, 0);
        }

        bool Acting(int round) => !_t.Finished && _t.Round == round && (_t.PhaseP == LedgerTrial.P.Inquiry || _t.PhaseP == LedgerTrial.P.Closing);

        int ClaimedMine()
        {
            var c = LedgerClient.ClaimsAbout(LedgerClient.MyIndex);
            return c.Count > 0 ? c[c.Count - 1].value : -1;
        }

        int DecideLine(int round)
        {
            if (_scn == "fail") return LedgerRules.MaxEntry; // deliberately absurd: three bad reckonings
            int mine = _myTruth >= 0 ? _myTruth : ClaimedMine();
            if (mine < 0) mine = Mathf.Max(LedgerClient.ReadA, LedgerClient.ReadB); // nobody told me: guess the larger reading
            if (_liarRole && !_caughtOnce && _liedTo >= 0) return Mathf.Min(LedgerRules.MaxEntry, mine + _lieGap);
            return mine;
        }

        // ================================================================== evidence
        IEnumerator Search()
        {
            if (_searchDone) yield break;
            _searchDone = true;
            int me = LedgerClient.MyIndex;
            int helpers = LedgerClient.Roster.Count(r => !r.Npc) - (_liarRole ? 1 : 0) - (LedgerClient.Roster.Count(r => !r.Npc) >= 3 ? 1 : 0);
            // honest humans split the room: index parity (the liar does not search); a single human checks everything
            var order = Enumerable.Range(0, LedgerSlots.Count).Where(s => s != LedgerSlots.Double).OrderBy(s => LedgerSlots.IsBox(s) ? 1 : 0).ThenBy(s => s).ToList();
            var humans = Enumerable.Range(0, LedgerClient.Roster.Count).Where(i => !LedgerClient.Roster[i].Npc && !(i == 1 && (_scn == "caught") && LedgerClient.Roster.Count(r => !r.Npc) >= 3)).ToList();
            int share = humans.IndexOf(me), shares = Mathf.Max(1, humans.Count);
            var mineSlots = share < 0 ? order : order.Where((s, k) => k % shares == share).ToList();
            Log($"searching {mineSlots.Count} places (share {share + 1}/{shares}, helpers={helpers})");
            foreach (var s in mineSlots)
            {
                if (_t.PhaseP != LedgerTrial.P.Inquiry || TrySettleMine()) break;
                if (_t.IsTrapTell(s)) { Log($"skipped slot {s}: fresh scratches"); continue; }
                if (LedgerSlots.IsBox(s) && _t.IsOpened(s)) continue;
                var pt = LedgerRoom.Instance?.SlotPoint(s);
                if (pt == null) continue;
                yield return GoTo(_t, pt, 1.1f);
                float hold = LedgerSlots.IsBox(s) && !_t.IsOpened(s) ? _t.C.boxFirstHold : _t.C.readHold;
                yield return new WaitForSeconds(hold * 0.5f);
                int before = LedgerClient.Read.Count;
                _t.LocalExamine(s);
                float w = 0f;
                while (LedgerClient.Read.Count == before && w < 0.8f) { w += Time.deltaTime; yield return null; }
                // share every one-person paper: someone else's figure may be in my half of the room
                foreach (var e in LedgerClient.Read.Values.ToList())
                    if (e.B < 0 && e.Seal != 2 && !LedgerClient.Pinned.ContainsKey(e.Id) && (EvKind)e.Kind != EvKind.Total) { _t.LocalPin(e.Id); Log($"pinned #{e.Id} ({(EvKind)e.Kind} about {LedgerClient.NameOf(e.A)})"); }
            }
            // wait for my partner's half (pins arrive as they find them)
            float t = 0f;
            while (!TrySettleMine() && t < 25f && _t.PhaseP == LedgerTrial.P.Inquiry) { t += Time.deltaTime; yield return null; }
            if (_myTruth >= 0)
            {
                int claimed = ClaimedMine();
                Log($"my paper settles it: {_myTruth} (claimed {claimed})");
                if (claimed >= 0 && claimed != _myTruth)
                {
                    var liar = LedgerClient.ClaimsAbout(LedgerClient.MyIndex).Last(c => c.value == claimed).speaker;
                    _t.LocalChat(ChatKind.Accuse, liar, 0, 0);
                    Log($"ACCUSE {LedgerClient.NameOf(liar)}: the claim {claimed} contradicts the pinned paper");
                    yield return new WaitForSeconds(0.6f);
                    _t.LocalChat(ChatKind.Readings, -1, LedgerClient.ReadA, LedgerClient.ReadB);
                }
            }
            else Log("no paper settled my debt; trusting the claim");
        }

        /// <summary>A clean one-person paper about me that only one of my two readings satisfies.</summary>
        bool TrySettleMine()
        {
            if (_myTruth >= 0) return true;
            int me = LedgerClient.MyIndex;
            foreach (var e in LedgerClient.Read.Values.Concat(LedgerClient.Pinned.Values))
            {
                if (e.A != me || e.B >= 0 || e.Seal == 2) continue;
                var ev = new Evidence { Id = e.Id, Kind = (EvKind)e.Kind, A = e.A, B = e.B, N = e.N, Flag = e.Flag };
                bool a = ev.HoldsFor(i => i == me ? LedgerClient.ReadA : 0, 0);
                bool b = ev.HoldsFor(i => i == me ? LedgerClient.ReadB : 0, 0);
                if (a != b) { _myTruth = a ? LedgerClient.ReadA : LedgerClient.ReadB; return true; }
            }
            return false;
        }

        // ================================================================== reviving
        bool AnyRevivableDown() => PlayerVitals.All.Any(v => v != null && v.State == VitalState.Downed && !v.ReviveUsed);

        IEnumerator ReviveDowned(int round)
        {
            if (round == 0 || !_vit.IsAlive) yield break;
            if (_liarRole && round > 0) _caughtOnce = true; // after a collection the liar plays it straight
            // the lowest-slot standing player does the reviving
            var standing = PlayerNetSync.All.Where(p => p != null && p.Vitals != null && p.Vitals.IsAlive).OrderBy(p => p.Slot.Value).ToList();
            if (standing.Count == 0 || standing[0] != _me) yield break;
            foreach (var v in PlayerVitals.All.ToList())
            {
                if (v == null || v.State != VitalState.Downed || v.ReviveUsed) continue;
                Log($"reviving client{v.OwnerClientId}");
                yield return GoTo(_t, v.transform, 0.9f);
                v.BeginReviveRpc();
                yield return new WaitForSeconds(v.reviveHoldSeconds + 0.3f);
                v.CompleteReviveRpc();
                float w = 0f;
                while (v.State == VitalState.Downed && w < 3f) { w += Time.deltaTime; yield return null; }
                Log($"client{v.OwnerClientId} is {v.State}");
            }
        }

        IEnumerator WaitUntilAliveOrNewRound(int round)
        {
            while (!_vit.IsAlive && _vit.IsAliveOrDowned && _t.Round == round && !_t.Finished) yield return null;
            if (_vit.IsAlive) { _caughtOnce |= _liarRole; Log("back on my feet"); }
        }

        // ================================================================== movement
        void SetupSimulation()
        {
            if (PlayerTypes.Motor == null || PlayerTypes.InputHub == null) return;
            var simT = Refl.T("HollowHours.Player.SimulatedInput");
            _hubSim = PlayerTypes.InputHub.GetField("Simulation", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
            _motor = GetComponent(PlayerTypes.Motor);
            if (simT == null || _hubSim == null || _motor == null) return;
            _sim = System.Activator.CreateInstance(simT);
            _simMove = simT.GetField("Move");
            _viewYaw = PlayerTypes.Motor.GetProperty("ViewYaw");
            _hubSim.SetValue(null, _sim);
        }

        void OnDestroy() { if (_hubSim != null && _hubSim.GetValue(null) == _sim) _hubSim.SetValue(null, null); }

        void Move(Vector3 v)
        {
            if (_sim == null) return;
            Vector2 m = Vector2.zero;
            if (v.sqrMagnitude > 0.0001f)
            {
                float yaw = _viewYaw != null ? (float)_viewYaw.GetValue(_motor) : 0f;
                var local = Quaternion.Inverse(Quaternion.Euler(0f, yaw, 0f)) * v.normalized;
                m = new Vector2(local.x, local.z);
            }
            _simMove.SetValue(_sim, m);
        }

        /// <summary>Walk toward a point for a few seconds (real input path), then step there if furniture is in the way.</summary>
        IEnumerator GoTo(LedgerTrial t, Transform target, float stop)
        {
            if (target == null) yield break;
            if (Shots && LedgerHud.Instance != null && LedgerHud.Instance.ModalKind == "Evidence") yield return Shot("ui_evidence", 0.6f);
            LedgerHud.Instance?.CloseModal(); // modals switch player input off
            Vector3 goal = target.position; goal.y = transform.position.y;
            Vector3 from = goal - transform.position; from.y = 0f;
            float time = 0f;
            while (time < 2.5f && _vit.IsAlive)
            {
                var d = goal - transform.position; d.y = 0f;
                if (d.magnitude <= stop) break;
                Move(d);
                time += Time.deltaTime;
                yield return null;
            }
            Move(Vector3.zero);
            var rest = goal - transform.position; rest.y = 0f;
            if (rest.magnitude > stop + 0.2f)
            {
                // a spot in front of the target on the side we came from, on our floor height
                var back = from.sqrMagnitude > 0.01f ? -from.normalized : -target.forward;
                var spot = goal + back * Mathf.Min(stop, 0.8f);
                spot.y = SpawnFloorY();
                _me.Link.Teleport(spot, Quaternion.LookRotation(-back, Vector3.up));
                yield return new WaitForSeconds(0.35f); // owner-authoritative position reaches the server
            }
        }

        float _floorY = float.NaN;
        bool _collShot;
        float SpawnFloorY()
        {
            if (float.IsNaN(_floorY)) _floorY = transform.position.y;
            return _floorY;
        }

        // ================================================================== UI screenshots (windowed host with -hh-shots)
        static bool Shots => !string.IsNullOrEmpty(NetLaunchArgs.ShotsDir) && !Application.isBatchMode && NetworkManager.Singleton != null && NetworkManager.Singleton.IsServer;

        IEnumerator Shot(string name, float settle = 0.8f)
        {
            yield return new WaitForSeconds(settle);
            System.IO.Directory.CreateDirectory(NetLaunchArgs.ShotsDir);
            var path = System.IO.Path.Combine(NetLaunchArgs.ShotsDir, $"ledger_{_scn}_{name}.png");
            ScreenCapture.CaptureScreenshot(path);
            yield return null; yield return null;
            Log($"screenshot {path}");
        }

        /// <summary>Open each panel once while the clerk talks (intro), so the windowed host captures the UI.</summary>
        IEnumerator UiTour()
        {
            var hud = LedgerHud.Instance;
            if (hud == null) yield break;
            yield return Shot("ui_papers", 1.2f);          // the intro card is open
            hud.CloseModal();
            yield return Shot("ui_hud", 0.6f);
            hud.OpenDesk(); yield return Shot("ui_desk");
            hud.OpenComposer(-1); yield return Shot("ui_talk");
            hud.OpenBoard(false); yield return Shot("ui_board");
            hud.CloseModal();
        }

        // ================================================================== result
        IEnumerator WatchResult()
        {
            SpawnFloorY();
            bool reckShot = false, settleShot = false;
            while (_t == null || !_t.Finished)
            {
                if (Shots && !reckShot && _t != null && _t.PhaseP == LedgerTrial.P.Reckoning && _t.TimeLeft < 1.5f) { reckShot = true; StartCoroutine(Shot("ui_reckoning", 0f)); }
                if (Shots && !settleShot && LedgerHud.Instance != null && LedgerHud.Instance.ModalKind == "Settlement") { settleShot = true; StartCoroutine(Shot("ui_settlement", 0.8f)); }
                if (Shots && _t != null && _t.PhaseP == LedgerTrial.P.Collection && !_collShot) { _collShot = true; StartCoroutine(Shot("ui_collection", 1.5f)); }
                yield return null;
            }
            _done = true;
            Move(Vector3.zero);
            yield return new WaitForSeconds(0.5f);
            var r = LedgerClient.Reveal;
            string tr = r.HasValue && r.Value.TDays != null ? string.Join(",", Enumerable.Range(0, r.Value.TDays.Length).Select(k => $"{r.Value.TFrom[k]}->{r.Value.TTo[k]}:{r.Value.TDays[k]}")) : "";
            Log($"RESULT {_t.State} scenario={_scn} index={LedgerClient.MyIndex} rounds={_t.Round + 1} myState={_vit.State} grace={Grace.Days} transfers=[{tr}] opened={(r.HasValue && r.Value.Opened)}");
            yield return new WaitForSeconds(NetworkManager.Singleton != null && NetworkManager.Singleton.IsHost ? 8f : 5f);
            int code = _t.State == TrialController.TrialState.Cleared ? 0 : 2;
            Log($"quitting (code {code})");
            Application.Quit(code);
        }
    }
}
