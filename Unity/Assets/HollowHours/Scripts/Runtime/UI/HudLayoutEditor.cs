// Hollow Hours — touch control layout editor (Settings → 操作 Controls → ボタン配置 Edit). Drag any control to move it,
// pick one and change its size, reset to the default layout. Saved in UIPrefs; the TouchHUD re-lays out live and
// InputHub hit-tests the moved buttons automatically (it uses their RectTransforms).
using System.Collections.Generic;
using HollowHours.Game;
using HollowHours.Player;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace HollowHours.UI
{
    public class HudLayoutEditor : MonoBehaviour
    {
        static HudLayoutEditor _inst;
        public static bool IsOpen => _inst != null && _inst._open;

        class Handle : MonoBehaviour, IPointerDownHandler, IDragHandler, IPointerUpHandler
        {
            public HudLayoutEditor ed; public int slot; public RectTransform target;
            public Image ring; public HText label;
            public void OnPointerDown(PointerEventData e) { ed.Select(this); Haptics.Tick(); }
            public void OnDrag(PointerEventData e) => ed.Drag(this, e.delta);
            public void OnPointerUp(PointerEventData e) => UIPrefs.Save();
        }

        Canvas _canvas;
        RectTransform _root, _safe;
        readonly List<Handle> _handles = new List<Handle>();
        Handle _sel;
        Slider _size;
        HText _sizeLabel, _sizeValue;
        bool _open, _binding;
        TouchHUD _hud;

        public static void Open()
        {
            var hud = TouchHUD.Instance;
            if (hud == null) return;
            if (_inst == null)
            {
                var go = new GameObject("HudLayoutEditor", typeof(RectTransform));
                go.layer = 5;
                go.transform.SetParent(hud.transform, false);
                _inst = go.AddComponent<HudLayoutEditor>();
                _inst._hud = hud;
                _inst.Build();
            }
            _inst.Show(true);
        }

        public static void Close() { if (_inst != null) _inst.Show(false); }

        void OnDestroy() { if (_inst == this) _inst = null; TouchHUD.LayoutPreview = false; }

        void Show(bool on)
        {
            _open = on;
            gameObject.SetActive(on);
            TouchHUD.LayoutPreview = on;
            PauseMenu.Current?.HideForLayout(on);
            if (on) { RefreshSlider(); if (_sel == null && _handles.Count > 0) Select(_handles[0]); }
            else UIPrefs.Save();
        }

        void Build()
        {
            _root = (RectTransform)transform;
            _root.anchorMin = Vector2.zero; _root.anchorMax = Vector2.one; _root.offsetMin = _root.offsetMax = Vector2.zero;
            _canvas = gameObject.AddComponent<Canvas>(); _canvas.overrideSorting = true; _canvas.sortingOrder = 70;
            gameObject.AddComponent<GraphicRaycaster>();

            var dim = HudKit.Image(_root, "Dim", new Color(0, 0, 0, 0.5f));
            HudKit.Stretch(dim.rectTransform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            dim.raycastTarget = true;

            // handles live in the same space as the TouchHUD's controls (its SafeArea/Controls rect)
            foreach (var b in _hud.buttons)
                if (b.rect != null) MakeHandle((int)b.id, b.rect, Label(b.id));
            if (_hud.joystickRest != null && _hud.joystick != null) MakeHandle(UIPrefs.JoystickSlot, _hud.joystickRest, "移動  Move", _hud.joystick.sizeDelta);

            _safe = HudKit.Fill(_root, "Safe");
            _safe.gameObject.AddComponent<SafeAreaFitter>().extraInset = new Vector2(40, 24);
            var head = HudKit.Image(_safe, "HeadScrim", new Color(0f, 0f, 0f, 0.55f), HudKit.GlowSprite);
            Pin(head.rectTransform, new Vector2(0.5f, 1), new Vector2(0, -100), new Vector2(1900, 360), new Vector2(0.5f, 0.5f));
            var title = HudKit.Text(_safe, "Title", 44, TextAnchor.UpperCenter, HudKit.Face.Serif, HudKit.Ink);
            Pin(title.rect, new Vector2(0.5f, 1), new Vector2(0, -20), new Vector2(1200, 60), new Vector2(0.5f, 1));
            title.text = "ボタン配置"; title.Shadow();
            var caps = HudKit.Caps(_safe, "Caps", 22, TextAnchor.UpperCenter, HudKit.InkDim, 30f);
            Pin(caps.rect, new Vector2(0.5f, 1), new Vector2(0, -82), new Vector2(1200, 32), new Vector2(0.5f, 1));
            caps.text = "Control layout"; caps.Shadow();
            var help = HudKit.Text(_safe, "Help", 28, TextAnchor.UpperCenter, HudKit.Face.Sans, HudKit.Ink);
            Pin(help.rect, new Vector2(0.5f, 1), new Vector2(0, -126), new Vector2(1300, 90), new Vector2(0.5f, 1));
            help.text = "ボタンをドラッグして動かす。選んだボタンの大きさを下で変える。\n<size=24><color=#E8E6E1B4>Drag a control to move it. Change the selected control's size below.</color></size>";
            help.Shadow();

            // bottom centre: size of the selected control + reset / done
            var bar = HudKit.Rect(_safe, "Bar", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0, -60), new Vector2(980, 250));
            var plate = HudKit.Image(bar, "Plate", HudKit.Plate, HudKit.RoundedSprite);
            HudKit.Stretch(plate.rectTransform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            _sizeLabel = HudKit.Text(bar, "SizeLabel", 30, TextAnchor.MiddleLeft, HudKit.Face.Sans, HudKit.Ink);
            Pin(_sizeLabel.rect, new Vector2(0, 1), new Vector2(40, -50), new Vector2(560, 44), new Vector2(0, 0.5f));
            _sizeValue = HudKit.Text(bar, "SizeValue", 30, TextAnchor.MiddleRight, HudKit.Face.Mono, HudKit.Ink);
            Pin(_sizeValue.rect, new Vector2(1, 1), new Vector2(-40, -50), new Vector2(200, 44), new Vector2(1, 0.5f));
            _size = MakeSlider(bar, new Vector2(0, -104), 900f);
            _size.minValue = 0.7f; _size.maxValue = 1.5f;
            _size.onValueChanged.AddListener(v => { if (_binding || _sel == null) return; var o = UIPrefs.GetButton(_sel.slot); UIPrefs.SetButton(_sel.slot, new Vector2(o.x, o.y), v); RefreshSlider(); });
            var reset = HudKit.Button(bar, "Reset", "元に戻す", "Reset", () => { UIPrefs.ResetLayout(); RefreshSlider(); Haptics.Bump(); }, new Vector2(300, 96));
            Pin((RectTransform)reset.transform, new Vector2(0, 0), new Vector2(40, 24), new Vector2(300, 96), new Vector2(0, 0));
            var done = HudKit.Button(bar, "Done", "完了", "Done", Close, new Vector2(300, 96), true);
            Pin((RectTransform)done.transform, new Vector2(1, 0), new Vector2(-40, 24), new Vector2(300, 96), new Vector2(1, 0));
        }

        static string Label(TouchButton id) => id switch
        {
            TouchButton.Action => "行動  Action",
            TouchButton.Jump => "跳ぶ  Jump",
            TouchButton.Crouch => "しゃがむ  Crouch",
            TouchButton.Camera => "視点  Camera",
            TouchButton.Pause => "一時停止  Pause",
            _ => id.ToString(),
        };

        void MakeHandle(int slot, RectTransform target, string label, Vector2? size = null)
        {
            var r = HudKit.Rect(_root, "Handle_" + slot, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, size ?? target.sizeDelta);
            var hit = r.gameObject.AddComponent<Image>(); hit.color = new Color(1, 1, 1, 0.001f); hit.raycastTarget = true;
            var h = r.gameObject.AddComponent<Handle>();
            h.ed = this; h.slot = slot; h.target = target;
            h.ring = HudKit.Image(r, "Ring", new Color(1, 1, 1, 0.5f), HudKit.RingSprite);
            HudKit.Stretch(h.ring.rectTransform, Vector2.zero, Vector2.one, new Vector2(-10, -10), new Vector2(10, 10));
            h.label = HudKit.Text(r, "Label", 22, TextAnchor.UpperCenter, HudKit.Face.Sans, HudKit.Ink).Shadow();
            h.label.rect.anchorMin = h.label.rect.anchorMax = new Vector2(0.5f, 0); h.label.rect.pivot = new Vector2(0.5f, 1);
            h.label.rect.anchoredPosition = new Vector2(0, -14); h.label.rect.sizeDelta = new Vector2(320, 30);
            h.label.text = label;
            _handles.Add(h);
        }

        static Slider MakeSlider(RectTransform parent, Vector2 pos, float width)
        {
            var rt = HudKit.Rect(parent, "Slider", new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0.5f, 0.5f), pos, new Vector2(width, 56));
            var hit = rt.gameObject.AddComponent<Image>(); hit.color = new Color(0, 0, 0, 0.001f);
            var track = HudKit.Image(rt, "Track", new Color(1, 1, 1, 0.22f));
            HudKit.Stretch(track.rectTransform, new Vector2(0, 0.5f), new Vector2(1, 0.5f), new Vector2(0, -1.5f), new Vector2(0, 1.5f));
            var fillArea = HudKit.Rect(rt, "FillArea", new Vector2(0, 0.5f), new Vector2(1, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(0, 3));
            var fill = HudKit.Image(fillArea, "Fill", HudKit.Ink);
            HudKit.Stretch(fill.rectTransform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            var handleArea = HudKit.Rect(rt, "HandleArea", Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero);
            var handle = HudKit.Image(handleArea, "Handle", HudKit.Ink, HudKit.DiscSprite);
            // the Slider stretches the handle to the area's height (56): keep it a 40 px circle
            handle.rectTransform.anchorMin = new Vector2(0, 0); handle.rectTransform.anchorMax = new Vector2(0, 1);
            handle.rectTransform.sizeDelta = new Vector2(40, 40 - 56);
            var s = rt.gameObject.AddComponent<Slider>();
            s.fillRect = fill.rectTransform; s.handleRect = handle.rectTransform; s.targetGraphic = handle;
            s.transition = Selectable.Transition.None;
            return s;
        }

        static void Pin(RectTransform r, Vector2 anchor, Vector2 pos, Vector2 size, Vector2 pivot)
        {
            r.anchorMin = r.anchorMax = anchor; r.pivot = pivot; r.anchoredPosition = pos; r.sizeDelta = size;
        }

        void Select(Handle h)
        {
            _sel = h;
            foreach (var x in _handles) x.ring.color = x == h ? HudKit.Accent : new Color(1, 1, 1, 0.5f);
            RefreshSlider();
        }

        void Drag(Handle h, Vector2 deltaPx)
        {
            float scale = _canvas.rootCanvas != null ? _canvas.rootCanvas.scaleFactor : 1f;
            var d = deltaPx / Mathf.Max(0.01f, scale);
            var o = UIPrefs.GetButton(h.slot);
            var next = new Vector2(o.x, o.y) + d;
            // keep it on screen: clamp the target's centre inside the safe area (in the target's parent space)
            var parent = h.target.parent as RectTransform;
            if (parent != null)
            {
                var pr = parent.rect;
                Vector2 home = h.target.anchoredPosition - new Vector2(o.x, o.y);
                Vector2 anchorPt = new Vector2(Mathf.Lerp(pr.xMin, pr.xMax, h.target.anchorMin.x), Mathf.Lerp(pr.yMin, pr.yMax, h.target.anchorMin.y));
                Vector2 c = anchorPt + home + next;
                float half = Mathf.Min(h.target.rect.width, h.target.rect.height) * 0.5f;
                c.x = Mathf.Clamp(c.x, pr.xMin + half, pr.xMax - half);
                c.y = Mathf.Clamp(c.y, pr.yMin + half, pr.yMax - half);
                next = c - anchorPt - home;
            }
            UIPrefs.SetButton(h.slot, next, o.z);
        }

        void RefreshSlider()
        {
            if (_size == null) return;
            _binding = true;
            float v = _sel != null ? UIPrefs.GetButton(_sel.slot).z : 1f;
            _size.SetValueWithoutNotify(v);
            _size.interactable = _sel != null && _sel.slot != UIPrefs.JoystickSlot;
            _sizeLabel.text = _sel != null ? $"大きさ  <size=24><color=#E8E6E1B4>Size —</color></size>  {_sel.label.text}" : "大きさ  Size";
            _sizeValue.text = _sel != null && _sel.slot == UIPrefs.JoystickSlot ? "—" : Mathf.RoundToInt(v * 100f) + "%";
            _binding = false;
        }

        void LateUpdate()
        {
            if (!_open) return;
            _hud.ApplyLayout();
            // handles follow their controls
            foreach (var h in _handles)
            {
                if (h.target == null) continue;
                var rt = (RectTransform)h.transform;
                rt.position = h.target.TransformPoint(h.target.rect.center);
                if (h.slot != UIPrefs.JoystickSlot) rt.sizeDelta = h.target.rect.size;
            }
            var pad = UnityEngine.InputSystem.Gamepad.current;
            var kb = UnityEngine.InputSystem.Keyboard.current;
            if ((pad != null && pad.buttonEast.wasPressedThisFrame) || (kb != null && kb.escapeKey.wasPressedThisFrame)) Close();
        }
    }
}
