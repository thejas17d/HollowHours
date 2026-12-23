using UnityEngine;

namespace HollowHours
{
    /// Small FPS / frame-time readout for device testing. Hidden by default (it used to cover the Grace widget):
    /// launch with -hh-perf, or tap with three fingers at once to toggle. One readout even when scenes stack.
    public class PerfHUD : MonoBehaviour
    {
        static bool s_Show;
        static bool s_ArgsRead;
        static PerfHUD s_Owner;
        float acc, frames, fps, worst, worstWindow;
        GUIStyle style;

        void OnEnable()
        {
            if (!s_ArgsRead)
            {
                s_ArgsRead = true;
                foreach (var a in System.Environment.GetCommandLineArgs()) if (a == "-hh-perf") s_Show = true;
            }
            if (s_Owner == null) s_Owner = this;
        }

        void OnDisable() { if (s_Owner == this) s_Owner = null; }

        void Update()
        {
            if (s_Owner == null) s_Owner = this;
            if (s_Owner != this) return;
            acc += Time.unscaledDeltaTime; frames++;
            worstWindow = Mathf.Max(worstWindow, Time.unscaledDeltaTime);
            if (acc >= 0.5f) { fps = frames / acc; worst = worstWindow * 1000f; acc = 0; frames = 0; worstWindow = 0; }
#if ENABLE_INPUT_SYSTEM
            var ts = UnityEngine.InputSystem.Touchscreen.current;
            if (ts != null)
            {
                int down = 0; bool began = false;
                foreach (var t in ts.touches)
                {
                    if (t.press.isPressed) down++;
                    if (t.press.wasPressedThisFrame) began = true;
                }
                if (began && down == 3) s_Show = !s_Show;
            }
            var kb = UnityEngine.InputSystem.Keyboard.current;
            if (kb != null && kb.f3Key.wasPressedThisFrame) s_Show = !s_Show;
#elif ENABLE_LEGACY_INPUT_MANAGER
            if (Input.touchCount == 3 && Input.GetTouch(2).phase == TouchPhase.Began) s_Show = !s_Show;
            if (Input.GetKeyDown(KeyCode.F3)) s_Show = !s_Show;
#endif
        }

        void OnGUI()
        {
            if (!s_Show || s_Owner != this) return;
            if (style == null) style = new GUIStyle(GUI.skin.label) { fontSize = Mathf.Max(18, Screen.height / 40) };
            var sa = Screen.safeArea;
            GUI.Label(new Rect(sa.x + 16, Screen.height - sa.yMax + 12, 600, 60), $"{fps:F0} fps  worst {worst:F0} ms  {Screen.width}x{Screen.height}", style);
        }
    }
}
