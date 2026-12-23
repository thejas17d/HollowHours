using UnityEngine;

namespace HollowHours.UI
{
    /// <summary>Fits this RectTransform to the safe area (notches, punch holes, rounded corners, gesture bars).
    /// Put it under a full-screen canvas. Reads UIScreen, so captures can simulate a phone.</summary>
    [RequireComponent(typeof(RectTransform))]
    [ExecuteAlways]
    public class SafeAreaFitter : MonoBehaviour
    {
        [Tooltip("Extra inset in reference pixels on every side (phones' rounded corners).")]
        public Vector2 extraInset = new Vector2(24f, 12f);
        Rect _last; Vector2 _lastScreen; int _lastVersion = -1;

        void OnEnable() => Apply(true);
        void Update() => Apply(false);

        void Apply(bool force)
        {
            var sa = UIScreen.SafeArea;
            var scr = UIScreen.Size;
            if (!force && sa == _last && scr == _lastScreen && _lastVersion == UIScreen.Version) return;
            _last = sa; _lastScreen = scr; _lastVersion = UIScreen.Version;
            if (scr.x <= 0 || scr.y <= 0) return;
            UIScreen.FitSafe((RectTransform)transform, extraInset);
        }
    }
}
