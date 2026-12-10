using HollowHours.Core;
using HollowHours.Game;
using HollowHours.Net;
using UnityEngine;

namespace HollowHours.Trials.Ledger
{
    public enum LedgerSpot : byte { Desk = 0, Bell = 1, Slot = 2, Loupe = 3, Board = 4, Npc = 5 }

    /// <summary>
    /// Everything the action button can use in the Ledger room. Added at runtime (every peer) to the scene markers that
    /// LedgerRoom exposes. Rules stay in LedgerTrial (server-validated); this only opens UI or sends a request.
    /// </summary>
    public class LedgerInteractable : MonoBehaviour, IInteractable
    {
        public LedgerSpot spot;
        public int index;          // slot index (Slot) / participant index (Npc)
        public LedgerTrial trial;
        float _holdStart = -1f;

        LedgerTrial T => trial != null ? trial : LedgerTrial.Instance;

        public Transform InteractPoint => transform;
        public InteractAnim Anim => spot == LedgerSpot.Slot ? (LedgerSlots.IsBox(index) || index == LedgerSlots.Double ? InteractAnim.PullLever : InteractAnim.PickUp)
                                  : spot == LedgerSpot.Bell ? InteractAnim.PressButton : InteractAnim.None;

        bool Opened => T != null && T.IsOpened(index);

        public float HoldSeconds
        {
            get
            {
                if (spot != LedgerSpot.Slot || T == null) return 0f;
                var c = T.C;
                if (index == LedgerSlots.Double && !Opened) return T.SingleHuman ? c.doubleSoloHold : c.doubleHold;
                if (LedgerSlots.IsBox(index) && !Opened) return c.boxFirstHold;
                return c.readHold;
            }
        }

        public string Prompt
        {
            get
            {
                switch (spot)
                {
                    case LedgerSpot.Desk: return "Write in the ledger";
                    case LedgerSpot.Bell: return LedgerClient.MyBell ? "Un-ring the bell (not ready)" : "Ring the bell (ready to close)";
                    case LedgerSpot.Loupe: return "Authenticate a pinned paper";
                    case LedgerSpot.Board: return "Read the board";
                    case LedgerSpot.Npc: return "Talk to " + LedgerClient.NameOf(index);
                }
                var (_, en) = LedgerSlots.Place(index);
                if (T != null && T.IsTrapTell(index)) return en + " — fresh scratches round the lock";
                if (index == LedgerSlots.Double && !Opened) return T != null && T.SingleHuman ? "Force both locks (long hold)" : "Turn one key (needs a second person)";
                if (LedgerSlots.IsBox(index) && !Opened) return "Open " + en;
                return "Examine: " + en;
            }
        }

        public string PromptJP
        {
            get
            {
                switch (spot)
                {
                    case LedgerSpot.Desk: return "台帳に記帳する";
                    case LedgerSpot.Bell: return LedgerClient.MyBell ? "呼び鈴を止める" : "呼び鈴を鳴らす";
                    case LedgerSpot.Loupe: return "虫眼鏡で鑑定する";
                    case LedgerSpot.Board: return "伝言板を見る";
                    case LedgerSpot.Npc: return LedgerClient.NameOf(index) + "と話す";
                }
                var (jp, _) = LedgerSlots.Place(index);
                if (T != null && T.IsTrapTell(index)) return jp + "：鍵穴のまわりに新しい傷";
                if (index == LedgerSlots.Double && !Opened) return "二重鍵を回す";
                return (LedgerSlots.IsBox(index) && !Opened ? "開ける：" : "調べる：") + jp;
            }
        }

        public bool CanInteract(GameObject who)
        {
            var t = T;
            if (t == null || !t.IsSpawned || t.Finished) return false;
            var v = who != null ? who.GetComponentInParent<PlayerVitals>() : null;
            if (v == null || !v.IsAlive) return false;
            bool acting = t.PhaseP == LedgerTrial.P.Inquiry || t.PhaseP == LedgerTrial.P.Closing;
            switch (spot)
            {
                case LedgerSpot.Board: return true;
                case LedgerSpot.Npc: return !t.IsOut(index) && LedgerClient.MyIndex >= 0;
                case LedgerSpot.Loupe: return acting && t.Variant.Forgery;
                default: return acting && LedgerClient.MyIndex >= 0;
            }
        }

        public void OnHold(GameObject who, bool holding)
        {
            if (spot != LedgerSpot.Slot) return;
            var sync = PlayerNetSync.Of(who);
            if (holding)
            {
                _holdStart = Time.time;
                sync?.LocalInteractAnim(Anim);
                sync?.SetLocalBusy(true);
                if (index == LedgerSlots.Double && !Opened) T?.LocalDoubleHold(true);
            }
            else
            {
                _holdStart = -1f;
                sync?.SetLocalBusy(false);
                if (index == LedgerSlots.Double) T?.LocalDoubleHold(false);
            }
        }

        public void Interact(GameObject who)
        {
            var t = T;
            if (t == null) return;
            var hud = LedgerHud.Instance;
            switch (spot)
            {
                case LedgerSpot.Desk: hud?.OpenDesk(); break;
                case LedgerSpot.Bell:
                    PlayerNetSync.Of(who)?.LocalInteractAnim(InteractAnim.PressButton);
                    if (!LedgerClient.MyBell && LedgerClient.MyEntry < 0) { GameHUD.Instance?.Toast("先に台帳に記帳を", "Write your line in the ledger first."); return; }
                    t.LocalBell(!LedgerClient.MyBell);
                    break;
                case LedgerSpot.Loupe: hud?.OpenBoard(true); break;
                case LedgerSpot.Board: hud?.OpenBoard(false); break;
                case LedgerSpot.Npc: hud?.OpenComposer(index); break;
                case LedgerSpot.Slot:
                    t.LocalExamine(index);
                    PlayerNetSync.Of(who)?.SetLocalBusy(false);
                    break;
            }
        }

        // ------------------------------------------------------------------ attach (every peer)
        public static LedgerInteractable Attach(Transform marker, LedgerSpot spot, int index, LedgerTrial trial, float size = 0.6f)
        {
            if (marker == null) return null;
            var c = marker.GetComponent<LedgerInteractable>();
            if (c == null) c = marker.gameObject.AddComponent<LedgerInteractable>();
            c.spot = spot; c.index = index; c.trial = trial;
            if (marker.GetComponent<Collider>() == null)
            {
                var box = marker.gameObject.AddComponent<BoxCollider>();
                box.isTrigger = true;
                box.size = Vector3.one * size;
            }
            return c;
        }

        public static void AttachAll(LedgerTrial trial)
        {
            var room = LedgerRoom.Instance;
            if (room == null) { NetLog.Warn("Ledger: no LedgerRoom in the scene — interactables missing"); return; }
            Attach(room.Desk, LedgerSpot.Desk, 0, trial, 0.9f);
            Attach(room.Bell, LedgerSpot.Bell, 0, trial, 0.35f);
            Attach(room.Loupe, LedgerSpot.Loupe, 0, trial, 0.35f);
            Attach(room.Board, LedgerSpot.Board, 0, trial, 1.0f);
            int n = 0;
            for (int s = 0; s < LedgerSlots.Count; s++) if (Attach(room.SlotPoint(s), LedgerSpot.Slot, s, trial, LedgerSlots.IsBox(s) ? 0.32f : 0.5f) != null) n++;
            NetLog.Event("ledger", $"interactables attached: slots={n}/{LedgerSlots.Count}");
        }

        /// <summary>NPC talk spots appear once the roster is known (NPC i ↔ participant index).</summary>
        public static void AttachNpc(Transform npcRoot, int participant, LedgerTrial trial) => Attach(npcRoot, LedgerSpot.Npc, participant, trial, 1.1f);
    }
}
