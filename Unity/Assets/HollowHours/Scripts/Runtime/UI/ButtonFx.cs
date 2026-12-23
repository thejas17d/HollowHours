// Hollow Hours — press / focus feedback for HudKit buttons.
using HollowHours.Game;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace HollowHours.UI
{
    /// <summary>Press / select feedback for HudKit buttons: slight press scale, brighter edge when selected (pad/keys), haptic tick.</summary>
    public class ButtonFx : MonoBehaviour, IPointerDownHandler, IPointerUpHandler, IPointerExitHandler, ISelectHandler, IDeselectHandler, ISubmitHandler
    {
        public Image edge;
        public HText jp, en;
        public bool accent;
        public bool selectedLook;
        bool _down, _focus;
        float _s = 1f, _edgeBase = -1f;
        Selectable _sel;

        void Awake() { _sel = GetComponent<Selectable>(); if (edge != null) _edgeBase = edge.color.a; }
        public void OnPointerDown(PointerEventData e) { if (_sel != null && !_sel.IsInteractable()) return; _down = true; Haptics.Tick(); }
        public void OnPointerUp(PointerEventData e) => _down = false;
        public void OnPointerExit(PointerEventData e) => _down = false;
        public void OnSelect(BaseEventData e) => _focus = true;
        public void OnDeselect(BaseEventData e) => _focus = false;
        public void OnSubmit(BaseEventData e) { _s = 0.94f; Haptics.Tick(); }
        void OnDisable() { _down = false; _focus = false; _s = 1f; transform.localScale = Vector3.one; }

        void Update()
        {
            _s = HudKit.Damp(_s, _down ? 0.96f : 1f, _down ? 40f : 18f);
            transform.localScale = new Vector3(_s, _s, 1f);
            if (edge != null)
            {
                if (_edgeBase < 0f) _edgeBase = edge.color.a;
                var c = edge.color;
                float want = _focus ? 0.9f : selectedLook ? 0.55f : _edgeBase;
                c.a = HudKit.Damp(c.a, want, 14f);
                edge.color = c;
            }
        }
    }
}
