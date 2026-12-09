// Hollow Hours — minimal segmented control: N text options, the chosen one bright with a thin underline.
using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace HollowHours.UI
{
    public class HHSegmented : MonoBehaviour
    {
        public Button[] options = new Button[0];
        public TextMeshProUGUI[] labels = new TextMeshProUGUI[0];
        public RectTransform indicator;
        public Color on = UITheme.TextColor, off = new Color(0.91f, 0.90f, 0.88f, 0.38f);

        public int Value { get; private set; }
        public event Action<int> Changed;

        void Awake()
        {
            for (int i = 0; i < options.Length; i++)
            {
                int k = i;
                if (options[i] != null) options[i].onClick.AddListener(() => Set(k, true));
            }
        }

        public void Set(int v, bool notify)
        {
            v = Mathf.Clamp(v, 0, Mathf.Max(0, options.Length - 1));
            bool changed = v != Value;
            Value = v;
            Refresh(true);
            if (notify && changed) Changed?.Invoke(v);
        }

        void Update() => Refresh(false);

        void Refresh(bool snap)
        {
            float dt = Time.unscaledDeltaTime;
            for (int i = 0; i < labels.Length; i++)
                if (labels[i] != null) labels[i].color = snap ? (i == Value ? on : off) : Color.Lerp(labels[i].color, i == Value ? on : off, 1f - Mathf.Exp(-14f * dt));
            if (indicator != null && Value < options.Length && options[Value] != null)
            {
                var t = (RectTransform)options[Value].transform;
                var parent = (RectTransform)indicator.parent;
                Vector2 local = parent.InverseTransformPoint(t.TransformPoint(t.rect.center));
                float w = labels.Length > Value && labels[Value] != null ? Mathf.Max(40f, labels[Value].preferredWidth * 0.9f) : t.rect.width * 0.6f;
                // 'local' is relative to the parent's pivot; anchoredPosition is relative to the indicator's anchor
                var pr = parent.rect;
                float anchorX = pr.xMin + pr.width * 0.5f * (indicator.anchorMin.x + indicator.anchorMax.x);
                var pos = new Vector2(local.x - anchorX, indicator.anchoredPosition.y);
                var size = new Vector2(w, indicator.sizeDelta.y);
                float k = snap ? 1f : 1f - Mathf.Exp(-16f * dt);
                indicator.anchoredPosition = Vector2.Lerp(indicator.anchoredPosition, pos, k);
                indicator.sizeDelta = Vector2.Lerp(indicator.sizeDelta, size, k);
            }
        }
    }
}
