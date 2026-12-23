using System;

namespace HollowHours.Story
{
    /// <summary>
    /// Story presentation flags other owners read (no dependencies on them). Set by the director's code on every peer.
    ///   Cinematic   — a story camera / title card owns the screen: hide touch controls and the gameplay HUD (ux), ignore input.
    ///   GraceHidden — the prologue has not explained Grace yet: hide the Grace counter (ux); it appears with the broadcast.
    ///   GracePulse  — Time.unscaledTime until which the Grace counter should pulse (it was just explained / changed by story).
    ///   CoachButton — the on-screen button a tutorial nudge is about (-1 none; values = HollowHours.Player.TouchButton), so the
    ///                 touch HUD can glow it.
    /// </summary>
    public static class StoryState
    {
        public static event Action Changed;

        static bool _cinematic, _graceHidden;
        static int _coachButton = -1;

        public static bool Cinematic { get => _cinematic; set { if (_cinematic == value) return; _cinematic = value; Changed?.Invoke(); } }
        public static bool GraceHidden { get => _graceHidden; set { if (_graceHidden == value) return; _graceHidden = value; Changed?.Invoke(); } }
        public static float GracePulseUntil { get; set; }
        public static int CoachButton { get => _coachButton; set { if (_coachButton == value) return; _coachButton = value; Changed?.Invoke(); } }

        /// <summary>The opening is running (any beat before the first Lantern).</summary>
        public static bool PrologueRunning { get; set; }

        public static void ResetAll()
        {
            PrologueRunning = false;
            Cinematic = false;
            GraceHidden = false;
            CoachButton = -1;
        }
    }
}
