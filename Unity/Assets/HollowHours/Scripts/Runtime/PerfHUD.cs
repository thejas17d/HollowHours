using UnityEngine;

namespace HollowHours
{
    /// Small FPS / frame-time readout for device testing. Tap the top-left corner to toggle.
    public class PerfHUD : MonoBehaviour
    {
        float acc, frames, fps, worst, worstWindow;
        bool show = true;
        GUIStyle style;

        void Update()
        {
            acc += Time.unscaledDeltaTime; frames++;
            worstWindow = Mathf.Max(worstWindow, Time.unscaledDeltaTime);
            if (acc >= 0.5f) { fps = frames / acc; worst = worstWindow * 1000f; acc = 0; frames = 0; worstWindow = 0; }
#if ENABLE_INPUT_SYSTEM
            var ts = UnityEngine.InputSystem.Touchscreen.current;
            if (ts != null && ts.primaryTouch.press.wasPressedThisFrame)
            {
                var p = ts.primaryTouch.position.ReadValue();
                if (p.x < Screen.width * 0.12f && p.y > Screen.height * 0.85f) show = !show;
            }
#elif ENABLE_LEGACY_INPUT_MANAGER
            if (Input.touchCount > 0 && Input.GetTouch(0).phase == TouchPhase.Began)
            {
                var p = Input.GetTouch(0).position;
                if (p.x < Screen.width * 0.12f && p.y > Screen.height * 0.85f) show = !show;
            }
#endif
        }

        void OnGUI()
        {
            if (!show) return;
            if (style == null) style = new GUIStyle(GUI.skin.label) { fontSize = Mathf.Max(18, Screen.height / 40) };
            GUI.Label(new Rect(16, 12, 600, 60), $"{fps:F0} fps  worst {worst:F0} ms  {Screen.width}x{Screen.height}", style);
        }
    }
}
