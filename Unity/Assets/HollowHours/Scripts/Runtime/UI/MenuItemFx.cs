// Hollow Hours — a quiet text menu item (Title main menu): a short rule left of the label grows and warms when the item is
// hovered, focused (gamepad / keyboard) or pressed; the label slides a few pixels right. No plates, no boxes.
using HollowHours.Game;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace HollowHours.UI
{
    public class MenuItemFx : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler, IPointerDownHandler, IPointerUpHandler, ISelectHandler, IDeselectHandler, ISubmitHandler
    {
        public Image mark;
        public RectTransform label;
        public bool accent;
        bool _hover, _focus, _down; float _k, _s = 1f; Vector2 _labelHome; bool _homeSet;
        Selectable _sel;

        void Awake() { _sel = GetComponent<Selectable>(); }
        public void OnPointerEnter(PointerEventData e) => _hover = true;
        public void OnPointerExit(PointerEventData e) { _hover = false; _down = false; }
        public void OnPointerDown(PointerEventData e) { if (_sel != null && !_sel.IsInteractable()) return; _down = true; Haptics.Tick(); }
        public void OnPointerUp(PointerEventData e) => _down = false;
        public void OnSelect(BaseEventData e) => _focus = true;
        public void OnDeselect(BaseEventData e) => _focus = false;
        public void OnSubmit(BaseEventData e) { _s = 0.96f; Haptics.Tick(); }
        void OnDisable() { _hover = _focus = _down = false; _k = 0f; _s = 1f; transform.localScale = Vector3.one; Apply(); }

        void Update()
        {
            bool on = (_hover && !Application.isMobilePlatform) || _focus || _down;
            _k = HudKit.Damp(_k, on ? 1f : 0f, 16f);
            _s = HudKit.Damp(_s, _down ? 0.97f : 1f, _down ? 40f : 18f);
            transform.localScale = new Vector3(_s, _s, 1f);
            Apply();
        }

        void Apply()
        {
            if (mark != null)
            {
                var r = mark.rectTransform;
                r.sizeDelta = new Vector2(Mathf.Lerp(accent ? 34f : 22f, 56f, _k), r.sizeDelta.y);
                var baseC = accent ? HudKit.Accent : new Color(HudKit.Ink.r, HudKit.Ink.g, HudKit.Ink.b, 0.45f);
                mark.color = Color.Lerp(baseC, accent ? HudKit.Accent : HudKit.Ink, _k);
            }
            if (label != null)
            {
                if (!_homeSet) { _labelHome = label.anchoredPosition; _homeSet = true; }
                label.anchoredPosition = _labelHome + new Vector2(14f * _k, 0f);
            }
        }
    }
}
