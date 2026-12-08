using System;
using System.Collections.Generic;
using System.Linq;
using StardewModdingAPI;
using StardewValley;

namespace EideeEasyFishing.SmokeTest
{
    /// <summary>Checks of the harness itself: guards, window, language, timeouts, and the cast driver.</summary>
    internal static class HarnessChecks
    {
        // A game-translated sample string: the Fair fishing booth question.
        private const string SampleStringKey = "Strings\\StringsFromCSFiles:Event.cs.1681";

        // The Beach cast driver aims at a power well below the maximum. The driver releases the
        // button on the first tick the power reaches the target, and the game charges one or two
        // more ticks (about 0.017 each) before the cast leaves the rod, so the released power is
        // accepted within this distance of the target.
        private const float DriverTargetPower = 0.5f;
        private const float DriverPowerTolerance = 0.05f;

        // A button no game or mod action is bound to, held by the timeout self-test.
        private const SButton SelftestHeldButton = SButton.F24;
        private const string SelftestConfigOption = "BiteFaster";

        /// <summary>
        /// Reports the guard self-test results together with the save, pause and window state
        /// the rest of the run depends on. The guards are re-read here, so a patch removed after
        /// the title-screen verification fails this check.
        /// </summary>
        public static IEnumerable<object> GuardsActive(CheckContext context)
        {
            Guards guards = context.Guards;
            guards.VerifyInstalled();

            bool saveOnNewDay = Game1.saveOnNewDay;
            bool pauseWhenOutOfFocus = Game1.options?.pauseWhenOutOfFocus ?? true;
            bool minimized = WindowControl.IsMinimized();

            var problems = new List<string>();
            problems.AddRange(guards.All.Where(guard => !guard.Passed).Select(guard => $"guard {guard.Name} failed ({guard.Detail}; {guard.BehaviorDetail})"));
            if (saveOnNewDay) problems.Add("saveOnNewDay is true");
            if (pauseWhenOutOfFocus) problems.Add("pauseWhenOutOfFocus is true");
            if (!minimized) problems.Add("the game window is not minimized");

            string guardStates = string.Join(", ", guards.All.Select(guard => $"{guard.Name}=installed:{guard.Installed}/behavior:{guard.Behavior}"));
            string tools = $"castMonitor={CastMonitor.InstallError ?? "installed"} screenCapture={ScreenCapture.InstallError ?? "installed"}";
            string state = $"{guardStates}; saveOnNewDay={saveOnNewDay} pauseWhenOutOfFocus={pauseWhenOutOfFocus} {WindowControl.Describe()} {context.Facts.DescribeMinimize()}; {tools}";
            if (problems.Count == 0)
            {
                context.Pass(state);
            }
            else
            {
                context.Fail($"{string.Join("; ", problems)} | {state}");
            }
            yield break;
        }

        /// <summary>
        /// Checks that the language requested with the run's language flag is the game's and
        /// SMAPI's language, with a sample of the game's own translated text. Skipped when the
        /// flag is absent.
        /// </summary>
        public static IEnumerable<object> LanguageApplied(CheckContext context)
        {
            RunFacts facts = context.Facts;
            LocalizedContentManager.LanguageCode? requested = context.Arguments.Language;
            LocalizedContentManager.LanguageCode actual = LocalizedContentManager.CurrentLanguageCode;
            LocalizedContentManager.LanguageCode modLocale = context.Helper.Translation.LocaleEnum;
            string sample;
            try
            {
                sample = Game1.content.LoadString(SampleStringKey);
            }
            catch (Exception ex)
            {
                sample = $"<{ex.GetType().Name}: {ex.Message}>";
            }

            string state = $"requested={requested?.ToString() ?? "none"} before={facts.LanguageBefore?.ToString() ?? "unknown"} actual={actual} smapiLocale={modLocale} " +
                $"error={facts.LanguageError ?? "none"} sample[{SampleStringKey}]=\"{sample}\"";
            if (requested == null)
            {
                context.Skip($"{RunArguments.LanguageFlag} was not given | {state}");
            }
            else if (facts.LanguageError == null && actual == requested && modLocale == requested)
            {
                context.Pass(state);
            }
            else
            {
                context.Fail($"the game or SMAPI language does not match the requested language | {state}");
            }
            yield break;
        }

        /// <summary>
        /// Leaves simulated input (a held button and the input simulator hook) and a changed mod
        /// option behind, then never finishes, so a run proves that the check timeout fires, that
        /// cleanup releases the input and restores the option, and that the next check runs.
        /// </summary>
        public static IEnumerable<object> SelftestTimeout(CheckContext context)
        {
            InputDriver.SetSimulator(new SmokeInputSimulator());
            string optionNote = "no option changed";
            ModAccess mod = context.Mod(out string modError);
            if (mod == null)
            {
                optionNote = $"no option changed: {modError}";
            }
            else if (mod.TryGetConfig(SelftestConfigOption, out object value, out string readError) && value is bool current)
            {
                optionNote = mod.TrySetConfig(SelftestConfigOption, !current, context.Cleanup, out string setError)
                    ? $"{SelftestConfigOption} set to {!current}"
                    : $"no option changed: {setError}";
            }
            else
            {
                optionNote = $"no option changed: {readError ?? $"{SelftestConfigOption} is not a bool"}";
            }

            context.Note($"holding {SelftestHeldButton} with the input simulator set; {optionNote}");
            while (true)
            {
                context.Input.Hold(SelftestHeldButton);
                yield return null;
            }
        }

        /// <summary>
        /// Never finishes and has no timeout. It exists so the launcher's deadline kill and state
        /// restore can be proven against a run that is stuck inside the world.
        /// </summary>
        public static IEnumerable<object> Hang(CheckContext context)
        {
            while (true)
            {
                yield return null;
            }
        }

        /// <summary>
        /// Keeps automatic recasting off in the recast scenarios of this launch, a negative
        /// control: the checks that wait for an automatic cast after the first catch must then fail
        /// while the cast driver still passes.
        /// </summary>
        public static IEnumerable<object> AutoRecastOffControl(CheckContext context)
        {
            context.Facts.AutoRecastForcedOff = true;
            context.Pass("automatic recasting stays off in this launch's recast scenarios; the checks that wait for an automatic cast after the first catch are expected to FAIL");
            yield break;
        }

        /// <summary>
        /// Positive control for the simulated manual cast: at the Beach spot, with the window
        /// minimized, a cast held to a partial target power releases at that power and lands on
        /// fishable water, and the driver leaves no simulated input behind.
        /// </summary>
        public static IEnumerable<object> CastDriverLandsPartialPower(CheckContext context)
        {
            if (CastMonitor.InstallError != null)
            {
                context.Fail(CastMonitor.InstallError);
                yield break;
            }
            ModAccess mod = context.Mod(out string modError);
            if (mod == null)
            {
                context.Fail(modError);
                yield break;
            }
            string optionError = Scenarios.ApplyPlainCastOptions(mod, context.Cleanup);
            if (optionError != null)
            {
                context.Fail(optionError);
                yield break;
            }
            context.Cleanup.Add("stopped fishing", Scenarios.StopFishing);

            if (!Scenarios.TryEquipRod(out string rodDetail))
            {
                context.Fail($"no fishing rod could be selected: {rodDetail}");
                yield break;
            }

            context.Note("going to the Beach spot");
            var spot = new StepResult();
            foreach (object step in Scenarios.GoToBeachSpot(spot)) yield return step;
            if (!spot.Ok)
            {
                context.Fail($"the Beach spot is not ready: {spot.Describe()}");
                yield break;
            }

            context.Note("casting");
            int before = CastMonitor.All.Count;
            var cast = new CastObservation();
            foreach (object step in ManualCasting.Cast(context.Helper, context.Input, CastRoute.GameInput, DriverTargetPower, cast)) yield return step;
            CastRecord record = CastMonitor.All.Skip(before).FirstOrDefault(candidate => candidate.Manual);
            bool inputLeft = context.Input.Active;

            var problems = new List<string>();
            if (!cast.Landed) problems.Add($"the cast did not land ({cast.Outcome})");
            if (record == null) problems.Add("the cast monitor recorded no manual cast");
            else if (record.ReleasePower is not { } power) problems.Add("no release power was recorded");
            else
            {
                if (Math.Abs(power - DriverTargetPower) > DriverPowerTolerance) problems.Add($"released at {power:R}, more than {DriverPowerTolerance} from the target {DriverTargetPower}");
                if (power >= 1f) problems.Add($"released at full power {power:R}");
            }
            if (cast.Landed && !cast.BobberTileFishable) problems.Add($"landed on ({cast.BobberTile.X},{cast.BobberTile.Y}), which is not fishable");
            if (!cast.MinimizedThroughout) problems.Add("the window was not minimized throughout the cast");
            if (inputLeft) problems.Add("simulated input was still in effect after the cast");

            string state = Text.Join($"record: {record?.Describe() ?? "none"}", $"cast: {cast.Describe()}", rodDetail, spot.Describe(), WindowControl.Describe());
            if (problems.Count == 0)
            {
                context.Pass(state);
            }
            else
            {
                context.Fail(Text.Join(string.Join("; ", problems), state));
            }
        }
    }
}
