using HollowHours.Core;
using HollowHours.Game;
using UnityEngine;

namespace HollowHours.Trials.Vending
{
    /// <summary>Shared checks for the Vending interactables (the server re-validates every request).</summary>
    static class VI
    {
        public static VendingTrial T => VendingTrial.Instance;
        public static bool Alive(GameObject who)
        {
            var v = who != null ? who.GetComponentInParent<PlayerVitals>() : null;
            return v == null || v.IsAlive;
        }
        public static bool Ordering => T != null && T.Ready && T.PhaseP == VendingTrial.P.Order && !T.Finished;
    }

    /// <summary>"自販機を使う / Use the machine": opens the machine panel (VendingUI). Hidden while the machine's flap holds a can.</summary>
    public class VendingMachineUse : MonoBehaviour, IInteractable
    {
        VendingWorld _w; int _m;
        public int MachineIndex => _m;
        public void Init(VendingWorld w, int m) { _w = w; _m = m; }
        void LateUpdate() { var vm = _w != null ? _w.Machine(_m) : null; if (vm != null) transform.position = vm.UsePoint; }

        public string Prompt
        {
            get
            {
                var t = VI.T;
                if (t != null && t.Leaking(_m)) return "Gas! Get away from the machine";
                return t != null && t.Ready ? $"Use machine No.{t.Puzzle.MachineNumber[_m]}" : "Use the machine";
            }
        }
        public string PromptJP
        {
            get
            {
                var t = VI.T;
                if (t != null && t.Leaking(_m)) return "ガス漏れ！離れろ";
                return t != null && t.Ready ? $"{t.Puzzle.MachineNumber[_m]}番の自販機を使う" : "自販機を使う";
            }
        }
        public Transform InteractPoint => transform;
        public float HoldSeconds => 0f;
        public InteractAnim Anim => InteractAnim.None;
        public bool CanInteract(GameObject who) => VI.Ordering && VI.Alive(who) && !VI.T.TrayTakeable(_m);
        public void Interact(GameObject who)
        {
            if (VI.T != null && VI.T.Leaking(_m)) { GameHUD.Instance?.Toast("ガスが漏れている", "It's leaking gas", 2f); return; }
            VendingUI.Instance?.OpenMachine(_m);
        }
        public void OnHold(GameObject who, bool holding) { }
    }

    /// <summary>"缶を取る / Take the can" from the take-out flap.</summary>
    public class VendingTrayTake : MonoBehaviour, IInteractable
    {
        VendingWorld _w; int _m;
        public int MachineIndex => _m;
        public void Init(VendingWorld w, int m) { _w = w; _m = m; }
        void LateUpdate() { var vm = _w != null ? _w.Machine(_m) : null; if (vm != null) transform.position = vm.TrayPoint; }

        public string Prompt => "Take the can";
        public string PromptJP => "缶を取る";
        public Transform InteractPoint => transform;
        public float HoldSeconds => VI.T != null ? VI.T.C.takeHoldSeconds : 0.6f;
        public InteractAnim Anim => InteractAnim.PickUp;
        public bool CanInteract(GameObject who) => VI.T != null && !VI.T.Finished && VI.Alive(who) && VI.T.TrayTakeable(_m);
        public void Interact(GameObject who) => VI.T?.RequestTake(_m);
        public void OnHold(GameObject who, bool holding) { }
    }

    /// <summary>"非常換気 / Emergency vent": hold the crank to run the ceiling fans.</summary>
    public class VendingVentCrank : MonoBehaviour, IInteractable
    {
        VendingWorld _w;
        public void Init(VendingWorld w) { _w = w; transform.localPosition = Vector3.zero; }

        public string Prompt => "Crank the emergency vent";
        public string PromptJP => "非常換気を回す";
        public Transform InteractPoint => transform;
        public float HoldSeconds => VI.T != null ? VI.T.C.ventHoldSeconds : 5f;
        public InteractAnim Anim => InteractAnim.PullLever;
        public bool CanInteract(GameObject who) => VI.Ordering && VI.Alive(who) && VI.T.VentReady;
        public void Interact(GameObject who) => VI.T?.RequestVent();
        public void OnHold(GameObject who, bool holding) { }
    }

    /// <summary>A can on the floor: "缶を拾う / Pick up the can".</summary>
    public class VendingFloorCan : MonoBehaviour, IInteractable
    {
        VendingWorld _w; ushort _id;
        public ushort CanId => _id;
        public void Set(VendingWorld w, ushort id) { _w = w; _id = id; }

        string Label
        {
            get
            {
                var t = VI.T;
                if (t == null || !t.TryGetCan(_id, out var c)) return "";
                if (c.Kind == CanKind.Starter) return "?";
                var s = t.SlotOf(c);
                return s != null ? s.Product.Kanji : "";
            }
        }
        public string Prompt => $"Pick up the can ({Label})";
        public string PromptJP => $"缶を拾う（{Label}）";
        public Transform InteractPoint => transform;
        public float HoldSeconds => 0f;
        public InteractAnim Anim => InteractAnim.PickUp;
        public bool CanInteract(GameObject who)
        {
            var t = VI.T;
            return enabled && t != null && !t.Finished && VI.Alive(who) && t.TryGetCan(_id, out var c) && c.Loc == CanLoc.Floor;
        }
        public void Interact(GameObject who) => VI.T?.RequestPickUp(_id);
        public void OnHold(GameObject who, bool holding) { }
    }
}
