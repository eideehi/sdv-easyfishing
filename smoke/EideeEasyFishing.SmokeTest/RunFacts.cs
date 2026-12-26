using System.Collections.Generic;
using StardewValley;

namespace EideeEasyFishing.SmokeTest
{
    /// <summary>
    /// Facts the runner and the checks record during a run and later checks rely on: the
    /// language set at the title screen, how early the window was minimized, the mod under test,
    /// the fishing scenarios, and the screenshots taken.
    /// </summary>
    internal sealed class RunFacts
    {
        /// <summary>The game language when the title screen finished loading, before any change.</summary>
        public LocalizedContentManager.LanguageCode? LanguageBefore { get; set; }

        /// <summary>The game language right after the requested language was set, or null when none was requested.</summary>
        public LocalizedContentManager.LanguageCode? LanguageAfterApply { get; set; }

        /// <summary>Why setting the requested language failed, or null.</summary>
        public string LanguageError { get; set; }

        /// <summary>Milliseconds from process start to the first minimize request.</summary>
        public long? MinimizeRequestedMs { get; set; }

        /// <summary>Whether the game reported its window active when the first minimize was requested.</summary>
        public bool? ActiveAtMinimizeRequest { get; set; }

        /// <summary>Milliseconds from process start to the first update tick that saw the window minimized.</summary>
        public long? FirstMinimizedMs { get; set; }

        /// <summary>Whether any update tick before the window was first seen minimized reported it active.</summary>
        public bool ActiveBeforeFirstMinimize { get; set; }

        /// <summary>Whether any update tick before the window was first seen minimized reported SDL input focus.</summary>
        public bool InputFocusBeforeFirstMinimize { get; set; }

        /// <summary>The number of update ticks observed before the window was first seen minimized.</summary>
        public int TicksBeforeFirstMinimize { get; set; }

        /// <summary>Whether a check already entered a festival in this launch. The game cannot enter a second one.</summary>
        public bool FestivalEntered { get; set; }

        /// <summary>Whether a day ending now aborts the run (armed once the world is ready).</summary>
        public bool DayEndingArmed { get; set; }

        /// <summary>The mod under test, once found.</summary>
        public ModAccess Mod { get; set; }

        /// <summary>Why the mod under test could not be reached, or null.</summary>
        public string ModError { get; set; }

        /// <summary>
        /// Whether the recast scenarios of this launch keep automatic recasting off, as a
        /// negative control for the checks that wait for an automatic cast.
        /// </summary>
        public bool AutoRecastForcedOff { get; set; }

        /// <summary>Only created for a dedicated two-player launch.</summary>
        public SplitScreenScenario SplitScreen { get; set; }

        /// <summary>The fishing scenarios of this launch by name.</summary>
        public Dictionary<string, RecastScenario> Scenarios { get; } = new();

        /// <summary>The screenshot files written in this launch, relative to the output folder.</summary>
        public List<string> Screenshots { get; } = new();

        /// <summary>The scenario with the given name, created on first use.</summary>
        public RecastScenario Scenario(string name)
        {
            if (!Scenarios.TryGetValue(name, out RecastScenario scenario))
            {
                scenario = new RecastScenario(name);
                Scenarios[name] = scenario;
            }
            return scenario;
        }

        /// <summary>The minimize timing as one log fragment.</summary>
        public string DescribeMinimize()
        {
            string first = FirstMinimizedMs == null ? "never" : $"{FirstMinimizedMs}ms";
            string requested = MinimizeRequestedMs == null ? "never" : $"{MinimizeRequestedMs}ms";
            string activeAtRequest = ActiveAtMinimizeRequest == null ? "unknown" : ActiveAtMinimizeRequest.ToString();
            return $"firstMinimizedAfterProcessStart={first} minimizeRequestedAfterProcessStart={requested} activeAtMinimizeRequest={activeAtRequest} activeBeforeFirstMinimize={ActiveBeforeFirstMinimize} inputFocusBeforeFirstMinimize={InputFocusBeforeFirstMinimize} ticksBeforeFirstMinimize={TicksBeforeFirstMinimize}";
        }
    }
}
