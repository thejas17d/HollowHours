using UnityEngine;

namespace HollowHours.Core
{
    /// <summary>
    /// Anything the context-action button can use: levers, breakers, couplers, a downed teammate (revive).
    /// The local player's Interactor finds the best IInteractable in reach, shows Prompt on the HUD and
    /// calls Interact on THIS client when the tap (HoldSeconds == 0) or hold completes.
    /// Implementations do their own networking (e.g. send a ServerRpc from Interact).
    /// </summary>
    public interface IInteractable
    {
        /// <summary>Short English prompt, e.g. "Pull release". Shown under PromptJP.</summary>
        string Prompt { get; }
        /// <summary>Short Japanese prompt, e.g. "解放レバーを引く". May be empty.</summary>
        string PromptJP { get; }
        /// <summary>Where the prompt / reach test is measured from.</summary>
        Transform InteractPoint { get; }
        /// <summary>0 = tap. &gt;0 = the button must be held this long (revive = 4 s).</summary>
        float HoldSeconds { get; }
        /// <summary>Animation to play while using it (see InteractAnim).</summary>
        InteractAnim Anim { get; }
        /// <summary>Can this player use it right now? 'who' is the interacting player's root GameObject.</summary>
        bool CanInteract(GameObject who);
        /// <summary>Called on the interacting client when the tap / hold completes.</summary>
        void Interact(GameObject who);
        /// <summary>Called on the interacting client when a hold starts (true) or is cancelled/finished (false).</summary>
        void OnHold(GameObject who, bool holding);
    }

    /// <summary>Animator int parameter "InteractType" values.</summary>
    public enum InteractAnim { None = 0, PressButton = 1, PullLever = 2, PickUp = 3, Revive = 4, PushHeavy = 5 }
}
