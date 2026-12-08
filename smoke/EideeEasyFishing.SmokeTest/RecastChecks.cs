using System;
using System.Collections.Generic;
using System.Linq;
using StardewValley;

namespace EideeEasyFishing.SmokeTest
{
    /// <summary>
    /// First cast checks with automatic recasting on: in the world and in each festival contest,
    /// one simulated manual cast lands and its first catch completes.
    /// </summary>
    internal static class RecastChecks
    {
        public const string WorldScenario = "world";
        public const string FairScenario = "fair";
        public const string IceScenario = "ice";

        // Target powers of the first manual cast. At the Beach and in the ice contest a cast
        // below about 0.66 power travels the minimum two tiles; in the Fair minigame only a cast
        // above about 0.91 clears the pond's unfishable edge, and the target stays far enough
        // below 1 that the released power still differs from a full-power cast.
        private const float BeachTargetPower = 0.5f;
        private const float FairTargetPower = 0.94f;
        private const float IceTargetPower = 0.5f;

        private const int CatchTimeoutMs = 30000;

        /// <summary>
        /// At the Beach spot with automatic recasting on: one simulated manual cast at partial
        /// power lands on fishable water and its first catch completes.
        /// </summary>
        public static IEnumerable<object> WorldFirstCastAndCatch(CheckContext context)
        {
            RecastScenario scenario = context.Facts.Scenario(WorldScenario);
            // Registered first, so it runs after the options are restored and the loop is off.
            context.Cleanup.Add("stopped fishing", Scenarios.StopFishing);
            var first = new StepResult();
            foreach (object step in FirstCastAndCatch(context, scenario, CastRoute.GameInput, BeachTargetPower, GoToBeach, first)) yield return step;
            ReportFirstCast(context, first);
        }

        /// <summary>
        /// In the Stardew Valley Fair, entered through the fishing booth with 50g: one simulated
        /// manual cast lands and its first catch completes.
        /// </summary>
        public static IEnumerable<object> FairFirstCastAndCatch(CheckContext context)
        {
            RecastScenario scenario = context.Facts.Scenario(FairScenario);
            if (!Scenarios.TryClaimFestival(context.Facts, out bool handOver, out string skipReason))
            {
                scenario.Attempted = true;
                scenario.Problem = skipReason;
                context.Skip(skipReason);
                yield break;
            }
            var first = new StepResult();
            foreach (object step in FirstCastAndCatch(context, scenario, CastRoute.MinigameKeyHandler, FairTargetPower, result => EnterFestival(context, handOver, Scenarios.FairFestivalId, "Town", result, () => Scenarios.StartFairFishing(scenario, result)), first)) yield return step;
            ReportFirstCast(context, first);
        }

        /// <summary>In the ice fishing contest, entered through the host and the main event: one simulated manual cast lands and its first catch completes.</summary>
        public static IEnumerable<object> IceFirstCastAndCatch(CheckContext context)
        {
            RecastScenario scenario = context.Facts.Scenario(IceScenario);
            if (!Scenarios.TryClaimFestival(context.Facts, out bool handOver, out string skipReason))
            {
                scenario.Attempted = true;
                scenario.Problem = skipReason;
                context.Skip(skipReason);
                yield break;
            }
            var first = new StepResult();
            foreach (object step in FirstCastAndCatch(context, scenario, CastRoute.GameInput, IceTargetPower, result => EnterFestival(context, handOver, Scenarios.IceFestivalId, "Forest", result, () => Scenarios.StartIceContest(scenario, result)), first)) yield return step;
            ReportFirstCast(context, first);
        }

        /// <summary>A screenshot of the Fair fishing minigame while it runs, for visual review.</summary>
        public static IEnumerable<object> FairSceneCaptured(CheckContext context)
        {
            return SceneCaptured(context, context.Facts.Scenario(FairScenario), "fair-fishing-contest", "fair_first_cast_and_catch");
        }

        /// <summary>A screenshot of the ice fishing contest while it runs, for visual review.</summary>
        public static IEnumerable<object> IceSceneCaptured(CheckContext context)
        {
            return SceneCaptured(context, context.Facts.Scenario(IceScenario), "ice-fishing-contest", "ice_first_cast_and_catch");
        }

        internal static IEnumerable<object> GoToBeach(StepResult result)
        {
            if (!Scenarios.TryEquipRod(out string rodDetail))
            {
                result.Notes.Add($"no fishing rod could be selected: {rodDetail}");
                yield break;
            }
            result.Notes.Add(rodDetail);
            foreach (object step in Scenarios.GoToBeachSpot(result)) yield return step;
        }

        /// <summary>
        /// Enters a festival, first handing over the festival this launch entered earlier when
        /// one is still active, then starts its contest. The hand-over must not attempt a save,
        /// and the day-ending sentinel must still be armed afterwards.
        /// </summary>
        private static IEnumerable<object> EnterFestival(CheckContext context, bool handOver, string festivalId, string locationName, StepResult result, Func<IEnumerable<object>> startContest)
        {
            if (handOver)
            {
                string from = Game1.CurrentEvent?.id;
                int savesBefore = context.Guards.BlockedSaves;
                var leave = new StepResult();
                foreach (object step in Scenarios.LeaveFestival(leave)) yield return step;
                int savesAfter = context.Guards.BlockedSaves;
                result.Notes.Add($"hand-over from {from}: {leave.Describe()}; blocked saves before={savesBefore} after={savesAfter}; dayEndingSentinelArmed={context.Facts.DayEndingArmed}");
                if (!leave.Ok) yield break;
                if (savesAfter != savesBefore)
                {
                    result.Notes.Insert(0, "a save was attempted during the festival hand-over");
                    yield break;
                }
                if (!context.Facts.DayEndingArmed)
                {
                    result.Notes.Insert(0, "the day-ending sentinel was not armed after the festival hand-over");
                    yield break;
                }
            }

            var entered = new StepResult();
            foreach (object step in Scenarios.EnterFestival(festivalId, locationName, entered)) yield return step;
            result.Notes.AddRange(entered.Notes);
            if (!entered.Ok) yield break;
            foreach (object step in startContest()) yield return step;
        }

        private static void ReportFirstCast(CheckContext context, StepResult first)
        {
            if (first.Ok)
            {
                context.Pass(first.Describe());
            }
            else
            {
                context.Fail($"positive control failed: {first.Describe()}");
            }
        }

        /// <summary>
        /// Sets up the scenario, turns on the options that catch and recast without input, makes
        /// the first manual cast and waits for its catch. The scenario records the cast for the
        /// checks that follow.
        /// </summary>
        internal static IEnumerable<object> FirstCastAndCatch(CheckContext context, RecastScenario scenario, CastRoute route, float targetPower, Func<StepResult, IEnumerable<object>> setUp, StepResult result)
        {
            scenario.Problem = null;
            scenario.Attempted = true;
            if (CastMonitor.InstallError != null)
            {
                scenario.Problem = CastMonitor.InstallError;
                result.Notes.Add(scenario.Problem);
                yield break;
            }
            ModAccess mod = context.Mod(out string modError);
            if (mod == null)
            {
                scenario.Problem = modError;
                result.Notes.Add(modError);
                yield break;
            }
            context.Note("setting up the scenario");
            var setup = new StepResult();
            foreach (object step in setUp(setup)) yield return step;
            result.Notes.Add(setup.Describe());
            if (!setup.Ok)
            {
                scenario.Problem = $"the scenario setup failed: {setup.Describe()}";
                yield break;
            }

            string optionError = Scenarios.ApplyRecastOptions(mod, context.Cleanup, !context.Facts.AutoRecastForcedOff);
            if (optionError != null)
            {
                scenario.Problem = optionError;
                result.Notes.Add(optionError);
                yield break;
            }

            context.Note("making the first manual cast");
            int before = CastMonitor.All.Count;
            var cast = new CastObservation();
            foreach (object step in ManualCasting.Cast(context.Helper, context.Input, route, targetPower, cast)) yield return step;
            CastRecord manual = CastMonitor.All.Skip(before).FirstOrDefault(candidate => candidate.Manual);
            result.Notes.Add($"manual cast: {cast.Describe()}");
            result.Notes.Add($"recorded: {manual?.Describe() ?? "none"}");

            string castProblem = null;
            if (!cast.Landed) castProblem = $"the manual cast did not land ({cast.Outcome})";
            else if (!cast.MinimizedThroughout) castProblem = "the game window was restored during the manual cast";
            else if (manual == null) castProblem = "the cast monitor recorded no manual cast";
            else if (manual.LandingTile == null) castProblem = "the cast monitor recorded no landing";
            else if (!manual.LandingFishable) castProblem = $"the manual cast landed on ({manual.LandingTile.Value.X},{manual.LandingTile.Value.Y}), which is not fishable";
            else if (manual.ReleasePower is not { } power || power >= 1f) castProblem = $"the manual cast was not released at partial power ({manual.ReleasePower?.ToString("R") ?? "none"})";
            if (castProblem != null)
            {
                scenario.Problem = castProblem;
                result.Notes.Insert(0, castProblem);
                yield break;
            }
            scenario.ManualCast = manual;

            context.Note("waiting for the first catch");
            var wait = new WaitResult();
            foreach (object step in Wait.Until(() => manual.Caught, CatchTimeoutMs, wait)) yield return step;
            result.Notes.Add(wait.Describe($"the first catch ({manual.CaughtItem ?? "?"})", CatchTimeoutMs));
            if (!wait.Met)
            {
                scenario.Problem = $"the first catch did not complete: {DescribeRod()}";
                result.Notes.Insert(0, scenario.Problem);
                yield break;
            }

            scenario.FirstCatchCompleted = true;
            result.Ok = true;
        }

        private static IEnumerable<object> SceneCaptured(CheckContext context, RecastScenario scenario, string name, string prerequisite)
        {
            if (!PrerequisiteMet(context, scenario, prerequisite)) yield break;
            if (scenario.Running == null || !scenario.Running())
            {
                context.Fail("the contest was no longer running when its screenshot was due");
                yield break;
            }

            // The frame is written only when the contest is still running on that very frame.
            var outcome = new CaptureOutcome();
            foreach (object step in ScreenCapture.Capture(context.OutputDirectory, $"{context.Check.Id}-{name}", outcome, () => scenario.Running())) yield return step;
            if (outcome.Captured)
            {
                context.Facts.Screenshots.Add(System.IO.Path.GetFileName(outcome.Path));
                context.Pass($"screenshot {System.IO.Path.GetFileName(outcome.Path)}: {outcome.Detail}");
            }
            else
            {
                context.Fail($"the required screenshot could not be captured: {outcome.Detail}");
            }
        }

        /// <summary>
        /// Reports why a check cannot use its scenario: FAIL when the scenario's first cast check
        /// was not selected in this launch, SKIP when it ran and did not complete. Returns whether
        /// the scenario is ready.
        /// </summary>
        private static bool PrerequisiteMet(CheckContext context, RecastScenario scenario, string prerequisite)
        {
            if (!scenario.Attempted)
            {
                context.Fail($"prerequisite {prerequisite} was not selected");
                return false;
            }
            if (!scenario.FirstCatchCompleted)
            {
                context.Skip($"prerequisite {prerequisite} did not complete: {scenario.Problem}");
                return false;
            }
            return true;
        }

        private static string DescribeRod()
        {
            if (Game1.player?.CurrentTool is not StardewValley.Tools.FishingRod rod) return $"tool={Game1.player?.CurrentTool?.QualifiedItemId ?? "none"}";
            return $"rod now: timingCast={rod.isTimingCast} casting={rod.isCasting} inAir={rod.castedButBobberStillInAir} fishing={rod.isFishing} nibbling={rod.isNibbling} hit={rod.hit} " +
                $"pulling={rod.pullingOutOfWater} fishCaught={rod.fishCaught} treasure={rod.showingTreasure} usingTool={Game1.player.UsingTool} menu={Game1.activeClickableMenu?.GetType().Name ?? "none"} castAttempts={CastMonitor.All.Count} timingCastStarts={CastMonitor.TimingCastStarts}";
        }
    }
}
