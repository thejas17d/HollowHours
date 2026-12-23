// Hollow Hours — fading panels for code-built screens.
using HollowHours.Game;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace HollowHours.UI
{
    /// <summary>
    /// Fading panel: Show(true/false) fades a CanvasGroup with a short rise (ease-out). Inactive when hidden, so hidden
    /// panels cost nothing. Uses unscaled time (menus work while the game is paused or slowed).
    /// </summary>
    public class UIPanel : MonoBehaviour
    {
        public float rise = 24f, fadeIn = 0.28f, fadeOut = 0.2f;
        public bool blocks = true;
        CanvasGroup _g; RectTransform _r; Vector2 _home; bool _homeSet;
        float _t; bool _on;
        public bool Visible => _on;
        public float Alpha => _g != null ? _g.alpha : 0f;

        void Init()
        {
            if (_g != null) return;
            _g = (TryGetComponent<CanvasGroup>(out var __c) ? __c : gameObject.AddComponent<CanvasGroup>());
            _r = (RectTransform)transform;
        }

        /// <summary>Show or hide. instant = no animation.</summary>
        public void Show(bool on, bool instant = false)
        {
            Init();
            if (!_homeSet) { _home = _r.anchoredPosition; _homeSet = true; }
            if (on && !gameObject.activeSelf) { gameObject.SetActive(true); if (!_on) _t = 0f; }
            _on = on;
            if (instant) { _t = on ? 1f : 0f; Apply(); if (!on) gameObject.SetActive(false); }
            _g.blocksRaycasts = on && blocks; _g.interactable = on;
        }

        /// <summary>Move the panel's resting position (it animates relative to this).</summary>
        public void SetHome(Vector2 pos) { Init(); _home = pos; _homeSet = true; Apply(); }

        void Update()
        {
            float dt = Time.unscaledDeltaTime;
            _t = Mathf.MoveTowards(_t, _on ? 1f : 0f, dt / Mathf.Max(0.01f, _on ? fadeIn : fadeOut));
            Apply();
            if (!_on && _t <= 0f) gameObject.SetActive(false);
        }

        void Apply()
        {
            if (_g == null) return;
            float e = HudKit.EaseOut(_t);
            _g.alpha = e;
            if (_homeSet) _r.anchoredPosition = _home + new Vector2(0f, -rise * (1f - e));
        }
    }
}
