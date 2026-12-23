// Hollow Hours — one place for the screen size and the safe area (notch / punch hole / rounded corners / gesture bar).
// Every UI layout of the ux owner reads these instead of Screen.*, so captures can simulate a phone in the editor.
using UnityEngine;

namespace HollowHours.UI
{
    public static class UIScreen
    {
        static Vector2? _size; static Rect? _safe;

        /// <summary>Captures / tests: pretend the screen is this size with this safe area (pixels, y up).</summary>
        public static void SetOverride(Vector2 size, Rect safe) { _size = size; _safe = safe; Version++; }
        public static void ClearOverride() { _size = null; _safe = null; Version++; }

        /// <summary>Bumped when an override changes (layouts that cache the safe area re-apply).</summary>
        public static int Version { get; private set; }

        /// <summary>True when launched for UI captures (env HH_UX_CAPTURE=1): e.g. the Title loads its backdrop in batchmode.</summary>
        public static bool CaptureMode => System.Environment.GetEnvironmentVariable("HH_UX_CAPTURE") == "1";

        public static Vector2 Size => _size ?? new Vector2(Mathf.Max(1, Screen.width), Mathf.Max(1, Screen.height));

        public static Rect SafeArea
        {
            get
            {
                if (_safe.HasValue) return _safe.Value;
                var s = Screen.safeArea;
                return s.width > 1 && s.height > 1 ? s : new Rect(0, 0, Size.x, Size.y);
            }
        }

        /// <summary>Safe area as normalised anchors (min, max).</summary>
        public static void SafeAnchors(out Vector2 min, out Vector2 max)
        {
            var sz = Size; var sa = SafeArea;
            min = new Vector2(Mathf.Clamp01(sa.xMin / sz.x), Mathf.Clamp01(sa.yMin / sz.y));
            max = new Vector2(Mathf.Clamp01(sa.xMax / sz.x), Mathf.Clamp01(sa.yMax / sz.y));
        }

        /// <summary>Fit a stretched RectTransform to the safe area (+ optional inset in canvas units).</summary>
        public static void FitSafe(RectTransform rt, Vector2 inset = default)
        {
            SafeAnchors(out var min, out var max);
            rt.anchorMin = min; rt.anchorMax = max;
            rt.offsetMin = inset; rt.offsetMax = -inset;
        }
    }
}
