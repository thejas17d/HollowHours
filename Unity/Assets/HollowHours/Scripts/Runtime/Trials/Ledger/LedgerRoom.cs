using System;
using System.Collections;
using HollowHours.Character;
using HollowHours.Game;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace HollowHours.Trials.Ledger
{
    /// <summary>
    /// Scene-side presentation of the Ledger room (built into Ledger.unity by LedgerBuilder; no networking here).
    /// Markers for the rules (desk, bell, evidence slots, NPC spots) and the moving parts: the vault door, wheel and bolts,
    /// the three counter drums, the over/short/open lamps, the deposit-box doors, the post exposure for "lights die".
    /// LedgerTrial drives it on every peer from replicated state and presentation RPCs.
    /// </summary>
    public class LedgerRoom : MonoBehaviour
    {
        public static LedgerRoom Instance { get; private set; }
        /// <summary>Sound cue hook for the audio owner: bell, drum_click, bolts, vault_open, trap, collect, books_closed, box_open.</summary>
        public static event Action<string, Vector3> Sfx;

        [Header("Rule markers")]
        public Transform desk, bell, loupe, board;
        [Tooltip("LedgerSlots order (0..21). Null = slot not present.")]
        public Transform[] slots = new Transform[LedgerSlots.Count];
        public Transform[] npcSpots = new Transform[4];

        [Header("Vault")]
        public Transform vaultDoor;      // pivot at the hinge, rotates around local Y
        public float vaultOpenAngle = -108f;
        public Transform vaultWheel;     // spins around local Z (the door's facing axis)
        public Transform[] bolts = new Transform[0]; // slide along local X (back into the door)
        public float boltTravel = 0.09f;
        public Light vaultInnerLight;
        public Transform[] drums = new Transform[3]; // hundreds, tens, ones — rotate around local X, 36° per digit
        [Tooltip("+1 or -1: which way the drums turn to bring the next digit up (depends on the FBX axis conversion).")]
        public float drumSign = 1f;
        public Renderer lampOver, lampShort, lampOpen;
        public TMPro.TextMeshPro targetText;

        [Header("Room")]
        public Transform[] boxDoors = new Transform[LedgerSlots.BoxCount + 1]; // 12 boxes + the double-lock door; hinge = local Y
        public float boxOpenAngle = -112f;
        public Volume volume;
        public Transform bellHammer;

        LedgerTrial _trial;
        float _exposureBase, _exposureTarget, _exposure;
        ColorAdjustments _ca;
        float _drumShown, _drumTarget;
        float _ringT;
        readonly float[] _boxAngle = new float[LedgerSlots.BoxCount + 1];
        readonly float[] _boxTarget = new float[LedgerSlots.BoxCount + 1];
        readonly Quaternion[] _boxRest = new Quaternion[LedgerSlots.BoxCount + 1];
        Quaternion _doorRest, _wheelRest;
        Quaternion[] _drumRest = new Quaternion[0];
        Vector3[] _boltRest;
        readonly GameObject[] _npcViews = new GameObject[4];
        readonly int[] _npcParticipant = { -1, -1, -1, -1 };
        int _rosterVersion = -1;
        Coroutine _reckon;
        MaterialPropertyBlock _mpb;
        static readonly int EmissionId = Shader.PropertyToID("_EmissionColor");
        int _lampDir; bool _lampOpen;
        float _talkUntil; int _talkNpc = -1;

        void Awake()
        {
            Instance = this;
            _mpb = new MaterialPropertyBlock();
            if (vaultDoor != null) _doorRest = vaultDoor.localRotation;
            if (vaultWheel != null) _wheelRest = vaultWheel.localRotation;
            _drumRest = new Quaternion[drums.Length];
            for (int i = 0; i < drums.Length; i++) _drumRest[i] = drums[i] != null ? drums[i].localRotation : Quaternion.identity;
            _boltRest = new Vector3[bolts.Length];
            for (int i = 0; i < bolts.Length; i++) if (bolts[i] != null) _boltRest[i] = bolts[i].localPosition;
            for (int i = 0; i < boxDoors.Length; i++) if (boxDoors[i] != null) _boxRest[i] = boxDoors[i].localRotation;
            if (vaultInnerLight != null) { vaultInnerLight.enabled = false; vaultInnerLight.intensity = 0f; }
            if (volume != null && volume.sharedProfile != null)
            {
                volume.profile = Instantiate(volume.sharedProfile); // runtime copy: never edit the asset
                volume.profile.TryGet(out _ca);
                if (_ca != null) { _exposureBase = _ca.postExposure.value; _ca.postExposure.overrideState = true; }
            }
            _exposure = _exposureTarget = _exposureBase;
            SetLampsNow(0, false);
        }

        void OnDestroy() { if (Instance == this) Instance = null; }

        public void Bind(LedgerTrial t) { _trial = t; }

        // ------------------------------------------------------------------ markers
        public Transform Desk => desk;
        public Transform Bell => bell;
        public Transform Loupe => loupe;
        public Transform Board => board;
        public Transform SlotPoint(int s) => s >= 0 && s < slots.Length ? slots[s] : null;

        static void Emit(string cue, Vector3 at) => Sfx?.Invoke(cue, at);

        // ------------------------------------------------------------------ per frame
        void Update()
        {
            float dt = Time.deltaTime;
            // exposure ("the lights die")
            _exposure = Mathf.MoveTowards(_exposure, _exposureTarget, dt * 4.5f);
            if (_ca != null) _ca.postExposure.value = _exposure;
            // drums
            if (Mathf.Abs(_drumShown - _drumTarget) > 0.001f)
            {
                float prev = _drumShown;
                _drumShown = Mathf.MoveTowards(_drumShown, _drumTarget, dt * Mathf.Max(6f, Mathf.Abs(_drumTarget - _drumShown) * 2.2f));
                if (Mathf.FloorToInt(prev) != Mathf.FloorToInt(_drumShown)) Emit("drum_click", drums.Length > 0 && drums[0] != null ? drums[0].position : transform.position);
                ApplyDrums(_drumShown);
            }
            // box doors
            for (int i = 0; i < boxDoors.Length; i++)
            {
                if (boxDoors[i] == null || Mathf.Approximately(_boxAngle[i], _boxTarget[i])) continue;
                _boxAngle[i] = Mathf.MoveTowards(_boxAngle[i], _boxTarget[i], dt * 260f);
                boxDoors[i].localRotation = _boxRest[i] * Quaternion.Euler(0f, _boxAngle[i], 0f);
            }
            // bell hammer wiggle
            if (bellHammer != null && _ringT > 0f)
            {
                _ringT = Mathf.Max(0f, _ringT - dt);
                bellHammer.localRotation = Quaternion.Euler(0f, 0f, Mathf.Sin(_ringT * 60f) * 14f * _ringT);
            }
            // NPCs: build views when the roster arrives, small "speaking" sway
            if (LedgerClient.Roster.Count != _rosterVersion) { _rosterVersion = LedgerClient.Roster.Count; BuildNpcViews(); }
            AnimateNpcs();
        }

        void ApplyDrums(float v)
        {
            v = Mathf.Max(0f, v);
            float ones = v % 10f;
            float tensBase = Mathf.Floor(v / 10f);
            float carry = Mathf.Clamp01((ones - 9f)); // tens rolls during the last tenth of a ones step
            float tens = (tensBase % 10f) + carry;
            float hundBase = Mathf.Floor(v / 100f);
            float hcarry = (tensBase % 10f) >= 9f ? carry : 0f;
            float hund = (hundBase % 10f) + hcarry;
            SetDrum(0, hund); SetDrum(1, tens); SetDrum(2, ones);
        }

        /// <summary>Editor screenshots / tests: show a value on the drums without animation (works in edit mode).</summary>
        public void ShowCounterNow(int value)
        {
            if (_drumRest.Length != drums.Length)
            {
                _drumRest = new Quaternion[drums.Length];
                for (int i = 0; i < drums.Length; i++) _drumRest[i] = drums[i] != null ? drums[i].localRotation : Quaternion.identity;
            }
            _drumShown = _drumTarget = value;
            ApplyDrums(value);
        }

        void SetDrum(int i, float digit)
        {
            if (i >= drums.Length || drums[i] == null || i >= _drumRest.Length) return;
            drums[i].localRotation = _drumRest[i] * Quaternion.Euler(digit * 36f * drumSign, 0f, 0f);
        }

        // ------------------------------------------------------------------ replicated state → visuals
        public void SetOpenedSlots(uint mask)
        {
            for (int b = 0; b <= LedgerSlots.BoxCount; b++)
            {
                int slot = b < LedgerSlots.BoxCount ? LedgerSlots.BoxFirst + b : LedgerSlots.Double;
                bool open = (mask & (1u << slot)) != 0;
                float target = open ? boxOpenAngle : 0f;
                if (!Mathf.Approximately(_boxTarget[b], target) && open && boxDoors[b] != null) Emit("box_open", boxDoors[b].position);
                _boxTarget[b] = target;
            }
        }

        public void SetOut(uint mask)
        {
            for (int k = 0; k < _npcViews.Length; k++)
            {
                int p = _npcParticipant[k];
                if (p < 0 || _npcViews[k] == null) continue;
                bool gone = (mask & (1u << p)) != 0;
                if (_npcViews[k].activeSelf == gone) _npcViews[k].SetActive(!gone);
            }
        }

        string _lastTarget;
        public void SetTarget(int total, bool closed)
        {
            if (targetText == null) return;
            string s = total >= 0 ? $"締め高  {total}万円" : (closed ? "締め高  ？？万円" : "締め高  —");
            if (s == _lastTarget) return;
            _lastTarget = s; targetText.text = s;
        }

        public void ResetCounter() { _drumTarget = 0f; }

        public void SetLamps(int dir, bool open)
        {
            if (dir == _lampDir && open == _lampOpen) return;
            SetLampsNow(dir, open);
        }

        void SetLampsNow(int dir, bool open)
        {
            _lampDir = dir; _lampOpen = open;
            Lamp(lampOver, dir > 0, new Color(4f, 0.35f, 0.25f));
            Lamp(lampShort, dir < 0, new Color(4f, 0.35f, 0.25f));
            Lamp(lampOpen, open, new Color(0.6f, 3.2f, 1.2f));
        }

        void Lamp(Renderer r, bool on, Color hdr)
        {
            if (r == null) return;
            r.GetPropertyBlock(_mpb);
            _mpb.SetColor(EmissionId, on ? hdr : hdr * 0.02f);
            r.SetPropertyBlock(_mpb);
        }

        // ------------------------------------------------------------------ events
        public void RingBell()
        {
            _ringT = 0.6f;
            Emit("bell", bell != null ? bell.position : transform.position);
        }

        public void TrapSnap(int slot)
        {
            int b = slot == LedgerSlots.Double ? LedgerSlots.BoxCount : slot - LedgerSlots.BoxFirst;
            if (b >= 0 && b < boxDoors.Length) { _boxAngle[b] = boxOpenAngle; _boxTarget[b] = boxOpenAngle * 0.35f; }
            GameHUD.Instance?.Flash(new Color(0.6f, 0.02f, 0.02f), 0.5f);
            Emit("trap", SlotPoint(slot) != null ? SlotPoint(slot).position : transform.position);
        }

        public void PlayReckoning(LedgerTrial t, int[] lines, double startAt, float perLine)
        {
            if (_reckon != null) StopCoroutine(_reckon);
            _reckon = StartCoroutine(Reckoning(t, lines, startAt, perLine));
        }

        IEnumerator Reckoning(LedgerTrial t, int[] lines, double startAt, float perLine)
        {
            _exposureTarget = _exposureBase - 0.9f;
            _drumTarget = 0f; _drumShown = 0f; ApplyDrums(0f);
            int sum = 0;
            for (int k = 0; k < lines.Length; k++)
            {
                while (t != null && t.ServerNow < startAt + k * perLine) yield return null;
                sum += lines[k];
                _drumTarget = sum;
            }
            yield return new WaitForSeconds(perLine);
            _exposureTarget = _exposureBase;
            _reckon = null;
        }

        public void PlayCollection(int dir, float dark)
        {
            SetLampsNow(dir, false);
            StartCoroutine(Dark(dark));
            Emit("collect", vaultDoor != null ? vaultDoor.position : transform.position);
        }

        IEnumerator Dark(float seconds)
        {
            yield return new WaitForSeconds(0.6f);
            _exposureTarget = _exposureBase - 7f;
            yield return new WaitForSeconds(seconds);
            _exposureTarget = _exposureBase;
        }

        public void PlayOpen() => StartCoroutine(Open());

        IEnumerator Open()
        {
            SetLampsNow(0, true);
            Emit("bolts", vaultDoor != null ? vaultDoor.position : transform.position);
            // wheel: two turns
            float t = 0f;
            while (t < 1.6f)
            {
                t += Time.deltaTime;
                if (vaultWheel != null) vaultWheel.localRotation = _wheelRest * Quaternion.Euler(0f, 0f, Ease(t / 1.6f) * 720f);
                yield return null;
            }
            // bolts retract
            t = 0f;
            while (t < 0.8f)
            {
                t += Time.deltaTime;
                for (int i = 0; i < bolts.Length; i++)
                    if (bolts[i] != null) bolts[i].localPosition = _boltRest[i] - Vector3.right * boltTravel * Ease(t / 0.8f) * Mathf.Sign(_boltRest[i].x == 0 ? 1 : _boltRest[i].x);
                yield return null;
            }
            Emit("vault_open", vaultDoor != null ? vaultDoor.position : transform.position);
            if (vaultInnerLight != null) vaultInnerLight.enabled = true;
            t = 0f;
            while (t < 4.2f)
            {
                t += Time.deltaTime;
                float k = Ease(t / 4.2f);
                if (vaultDoor != null) vaultDoor.localRotation = _doorRest * Quaternion.Euler(0f, vaultOpenAngle * k, 0f);
                if (vaultInnerLight != null) vaultInnerLight.intensity = 2.4f * k;
                yield return null;
            }
        }

        public void PlayBooksClosed()
        {
            SetLampsNow(1, false);
            Lamp(lampShort, true, new Color(4f, 0.35f, 0.25f));
            _exposureTarget = _exposureBase - 4f;
            Emit("books_closed", transform.position);
        }

        static float Ease(float x) { x = Mathf.Clamp01(x); return x * x * (3f - 2f * x); }

        // ------------------------------------------------------------------ NPC ledger-holders
        void BuildNpcViews()
        {
            var cat = SurvivorCatalog.Instance != null ? SurvivorCatalog.Instance : SurvivorCatalog.Load();
            for (int p = 0; p < LedgerClient.Roster.Count; p++)
            {
                var r = LedgerClient.Roster[p];
                if (!r.Npc || r.NpcId < 0 || r.NpcId >= npcSpots.Length) continue;
                int k = r.NpcId;
                if (_npcViews[k] != null && _npcParticipant[k] == p) continue;
                var spot = npcSpots[k];
                if (spot == null) continue;
                _npcParticipant[k] = p;
                if (_npcViews[k] == null)
                {
                    var root = new GameObject($"NPC_{r.Name}");
                    root.transform.SetPositionAndRotation(spot.position, spot.rotation);
                    root.transform.SetParent(transform, true);
                    if (cat != null && cat.Count > 0)
                    {
                        var e = cat.Get(k + 1); // offset so NPCs rarely share the solo player's default survivor
                        if (e != null && e.Prefab != null)
                        {
                            var vis = Instantiate(e.Prefab, root.transform, false);
                            vis.name = "Visual";
                            var anim = vis.GetComponentInChildren<Animator>();
                            if (anim != null) { anim.SetBool("Grounded", true); anim.SetFloat("Tension", 0.55f + 0.1f * k); }
                        }
                    }
                    var talk = new GameObject("Talk");
                    talk.transform.SetParent(root.transform, false);
                    talk.transform.localPosition = new Vector3(0f, 1.15f, 0f);
                    LedgerInteractable.AttachNpc(talk.transform, p, _trial != null ? _trial : LedgerTrial.Instance);
                    _npcViews[k] = root;
                }
            }
        }

        public void NpcTalk(int participant)
        {
            _talkNpc = participant; _talkUntil = Time.time + 3f;
        }

        void AnimateNpcs()
        {
            for (int k = 0; k < _npcViews.Length; k++)
            {
                var v = _npcViews[k];
                if (v == null || !v.activeSelf) continue;
                var vis = v.transform.Find("Visual");
                if (vis == null) continue;
                bool talking = _npcParticipant[k] == _talkNpc && Time.time < _talkUntil;
                // face the nearest player a little while speaking; settle back otherwise
                var cam = Camera.main;
                Quaternion want = Quaternion.identity;
                if (talking && cam != null)
                {
                    var d = cam.transform.position - v.transform.position; d.y = 0f;
                    if (d.sqrMagnitude > 0.01f)
                    {
                        float yaw = Vector3.SignedAngle(v.transform.forward, d, Vector3.up);
                        want = Quaternion.Euler(0f, Mathf.Clamp(yaw, -50f, 50f), 0f);
                    }
                }
                vis.localRotation = Quaternion.Slerp(vis.localRotation, want, Time.deltaTime * 2.5f);
            }
        }
    }
}
