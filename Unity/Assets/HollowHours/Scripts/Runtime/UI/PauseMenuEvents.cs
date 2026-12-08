using System;

namespace HollowHours.UI
{
    /// <summary>Raised by the player's pause menu. net subscribes LeaveRequested and leaves the session.</summary>
    public static class PauseMenuEvents
    {
        /// <summary>The player pressed "Leave" (退出) and confirmed.</summary>
        public static event Action LeaveRequested;
        /// <summary>The pause menu opened (true) / closed (false). GameHUD may dim itself.</summary>
        public static event Action<bool> MenuToggled;
        public static bool IsOpen { get; private set; }

        public static bool HasLeaveListeners => LeaveRequested != null;
        internal static void RaiseLeave() => LeaveRequested?.Invoke();
        internal static void SetOpen(bool open) { if (IsOpen == open) return; IsOpen = open; MenuToggled?.Invoke(open); }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() { IsOpen = false; }
    }
}
