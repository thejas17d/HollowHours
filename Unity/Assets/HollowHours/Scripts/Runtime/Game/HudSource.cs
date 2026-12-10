using System.Collections.Generic;
using HollowHours.Trials;

namespace HollowHours.Game
{
    /// <summary>
    /// What the GameHUD's top-centre objective, top-right LCD readouts and shared progress bar show.
    /// A running trial (TrialController) is the source; outside trials the loop sets HudSources.Ambient (hub: day/night).
    /// </summary>
    public interface IHudSource
    {
        string ObjectiveJP { get; }
        string ObjectiveEN { get; }
        void GetReadouts(List<TrialController.Readout> list);
        bool GetProgress(out string jp, out string en, out float value);
    }

    public static class HudSources
    {
        /// <summary>Shown when no trial is active (the hub). Set/cleared by HollowHours.Loop.Campaign.</summary>
        public static IHudSource Ambient;
    }
}
