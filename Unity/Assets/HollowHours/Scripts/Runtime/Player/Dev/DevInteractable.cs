// Hollow Hours — dev only: a test lever/button implementing IInteractable (tap or hold) that lights up when used.
using HollowHours.Core;
using UnityEngine;

namespace HollowHours.Player
{
    public class DevInteractable : MonoBehaviour, IInteractable
    {
        public string promptEN = "Pull lever";
        public string promptJP = "レバーを引く";
        public float holdSeconds = 1.5f;
        public InteractAnim anim = InteractAnim.PullLever;
        public Renderer indicator;
        public Color idle = new Color(0.6f, 0.08f, 0.1f), done = new Color(0.1f, 0.7f, 0.35f);

        public int Uses { get; private set; }
        public bool Holding { get; private set; }

        public string Prompt => promptEN;
        public string PromptJP => promptJP;
        public Transform InteractPoint => transform;
        public float HoldSeconds => holdSeconds;
        public InteractAnim Anim => anim;
        public bool CanInteract(GameObject who) => true;
        public void Interact(GameObject who) { Uses++; Paint(done); }
        public void OnHold(GameObject who, bool holding) { Holding = holding; }

        void Start() => Paint(idle);

        void Paint(Color c)
        {
            if (indicator == null) return;
            var mpb = new MaterialPropertyBlock();
            indicator.GetPropertyBlock(mpb);
            mpb.SetColor("_BaseColor", c); mpb.SetColor("_EmissionColor", c * 2f);
            indicator.SetPropertyBlock(mpb);
        }
    }
}
