// Hollow Hours — a stand-in interactable for UI captures and the control-layout preview.
// It does nothing when used; it only gives the HUD a real prompt (text, icon, tap or hold) to draw.
using HollowHours.Core;
using UnityEngine;

namespace HollowHours.UI
{
    public class UIPreviewInteractable : MonoBehaviour, IInteractable
    {
        public string promptEN = "Open the shutter";
        public string promptJP = "シャッターを開ける";
        public float holdSeconds;
        public InteractAnim anim = InteractAnim.PullLever;

        public string Prompt => promptEN;
        public string PromptJP => promptJP;
        public Transform InteractPoint => transform;
        public float HoldSeconds => holdSeconds;
        public InteractAnim Anim => anim;
        public bool CanInteract(GameObject who) => true;
        public void Interact(GameObject who) { }
        public void OnHold(GameObject who, bool holding) { }

        /// <summary>Create one in front of a transform (chest height), with a small trigger so the Interactor finds it.</summary>
        public static UIPreviewInteractable Spawn(Transform player, float distance, string jp, string en, float hold, InteractAnim anim)
        {
            var go = new GameObject("UIPreviewInteractable");
            var fwd = player.forward; fwd.y = 0; if (fwd.sqrMagnitude < 0.01f) fwd = Vector3.forward; fwd.Normalize();
            go.transform.position = player.position + fwd * distance + Vector3.up * 1.1f;
            var box = go.AddComponent<BoxCollider>(); box.isTrigger = true; box.size = Vector3.one * 0.3f;
            var it = go.AddComponent<UIPreviewInteractable>();
            it.promptJP = jp; it.promptEN = en; it.holdSeconds = hold; it.anim = anim;
            return it;
        }
    }
}
