using UnityEngine;

namespace HollowHours.UI
{
    /// <summary>Fits this RectTransform to Screen.safeArea (notches, rounded corners, gesture bars). Put it under a full-screen canvas.</summary>
    [RequireComponent(typeof(RectTransform))]
    [ExecuteAlways]
    public class SafeAreaFitter : MonoBehaviour
    {
        [Tooltip("Extra inset in reference pixels on every side (phones' rounded corners).")]
        public Vector2 extraInset = new Vector2(24f, 12f);
        Rect _last; Vector2Int _lastScreen;

        void OnEnable() => Apply(true);
        void Update() => Apply(false);

        void Apply(bool force)
        {
            var sa = Screen.safeArea;
            var scr = new Vector2Int(Screen.width, Screen.height);
            if (!force && sa == _last && scr == _lastScreen) return;
            _last = sa; _lastScreen = scr;
            if (scr.x <= 0 || scr.y <= 0) return;
            var rt = (RectTransform)transform;
            Vector2 min = new Vector2(sa.xMin / scr.x, sa.yMin / scr.y);
            Vector2 max = new Vector2(sa.xMax / scr.x, sa.yMax / scr.y);
            rt.anchorMin = min; rt.anchorMax = max;
            rt.offsetMin = extraInset; rt.offsetMax = -extraInset;
        }
    }
}
