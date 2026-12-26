using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using HarmonyLib;
using Microsoft.Xna.Framework;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewValley;
using StardewValley.Menus;

namespace EideeEasyFishing.SmokeTest
{
    /// <summary>
    /// Drives one smoke run: verifies the guards at the title screen, creates an unsaved world,
    /// runs the selected checks one after another, writes the summary and quits the game.
    /// </summary>
    internal sealed class SmokeRunner
    {
        private const string LogPrefix = "[EEF Smoke]";
        private const string ReadyFileName = "ready";
        private const string PlayerName = "EefSmoke";

        // Ids of the FAIL lines that report why a run stopped early.
        private const string ArgumentsFailureId = "harness_args";
        private const string OutputFailureId = "harness_output";
        private const string GuardsFailureId = "harness_guards";
        private const string SaveAttemptFailureId = "harness_save_blocked";
        private const string DayEndingFailureId = "harness_day_ending";
        private const string ErrorFailureId = "harness_error";
        private const string WatchdogFailureId = "harness_watchdog";

        // Added to the sum of the selected checks' timeouts to form the run's watchdog bound,
        // for the waits between checks and the minimize wait.
        private const int WatchdogMarginMs = 60000;

        // Upper bound on how long the run waits for SDL to report the window minimized before
        // the first check. This is a condition wait with a bound, not a delay: it ends as soon as
        // the window reports minimized.
        private const int MinimizeWaitMaxTicks = 600;

        // How often the minimize request is repeated while waiting, because the game can restore
        // the window while it applies a new display mode.
        private const int MinimizeRetryIntervalTicks = 30;

        private readonly IModHelper _helper;
        private readonly IMonitor _monitor;
        private readonly RunArguments _arguments;
        private readonly DateTime _processStart = Process.GetCurrentProcess().StartTime;
        private readonly List<CheckResult> _results = new();
        private readonly RunFacts _facts = new();
        private readonly Dictionary<string, CleanupList> _scenarioCleanups = new();
        private readonly InputDriver _input;

        private Guards _guards;
        private IReadOnlyList<SmokeCheck> _selected = Array.Empty<SmokeCheck>();
        private IReadOnlyList<string> _refused = Array.Empty<string>();
        private string _outputDirectory;
        private string _outputError;
        private IEnumerator<object> _routine;
        private SmokeCheck _currentCheck;
        private Stopwatch _currentCheckTimer;
        private string _currentCheckWindowState;
        private long? _worldReadyMs;
        private Stopwatch _sinceWorldReady;
        private long? _watchdogMs;
        private bool _dayEndingArmed;
        private bool _finished;
        private bool _exitRequested;

        public SmokeRunner(IModHelper helper, IMonitor monitor, RunArguments arguments)
        {
            _helper = helper;
            _monitor = monitor;
            _arguments = arguments;
            _input = new InputDriver(helper);
        }

        /// <summary>Installs the guards and subscribes the runner. Called from the mod's entry point.</summary>
        public void Start(Harmony harmony)
        {
            _guards = new Guards(_monitor, harmony.Id, reason => Abort(SaveAttemptFailureId, reason));
            _guards.Install(harmony);
            _helper.Events.GameLoop.DayEnding += OnDayEnding;
            _guards.MarkDayEndingSubscribed();
            if (_arguments.SimulateGuardFailure)
            {
                _guards.SimulateMissingMember();
            }

            // Harness tools used by the checks. A failed install is reported by the checks that
            // need the tool.
            CastMonitor.Install(harmony, _input);
            ScreenCapture.Install(harmony);

            _selected = CheckCatalog.Select(_arguments.RequestedTokens, out _refused);
            foreach (string id in _refused)
            {
                _monitor.Log($"{LogPrefix} REFUSED {id}: unknown check id", LogLevel.Warn);
            }

            PrepareOutputDirectory();

            _routine = Run().GetEnumerator();
            _helper.Events.GameLoop.UpdateTicked += OnUpdateTicked;
        }

        private void PrepareOutputDirectory()
        {
            if (_arguments.RunId == null) return;
            try
            {
                string directory = Path.Combine(_helper.DirectoryPath, "out", _arguments.RunId);
                if (Directory.Exists(directory))
                {
                    Directory.Delete(directory, recursive: true);
                }
                Directory.CreateDirectory(directory);
                _outputDirectory = directory;
            }
            catch (Exception ex)
            {
                _outputError = $"could not prepare the output directory: {ex.GetType().Name}: {ex.Message}";
            }
        }

        private long MillisecondsSinceProcessStart()
        {
            return (long)(DateTime.Now - _processStart).TotalMilliseconds;
        }

        private void OnUpdateTicked(object sender, UpdateTickedEventArgs e)
        {
            if (_finished) return;
            // SMAPI updates each local screen. Only screen zero owns the run and its watchdog.
            if (Context.ScreenId != 0)
            {
                _facts.SplitScreen?.UpdateGuest();
                return;
            }

            TrackFirstMinimize();

            if (_sinceWorldReady != null)
            {
                if (_watchdogMs != null && _sinceWorldReady.ElapsedMilliseconds >= _watchdogMs)
                {
                    Abort(WatchdogFailureId, $"the run passed its watchdog bound of {_watchdogMs}ms after world ready");
                    return;
                }
                try
                {
                    CastMonitor.Update();
                }
                catch (Exception ex)
                {
                    _monitor.Log($"{LogPrefix} cast monitor update failed: {ex}", LogLevel.Error);
                }
            }

            bool more;
            try
            {
                more = _routine.MoveNext();
            }
            catch (Exception ex)
            {
                _monitor.Log(ex.ToString(), LogLevel.Error);
                Abort(ErrorFailureId, $"unexpected exception in the runner: {ex.GetType().Name}: {ex.Message}");
                return;
            }

            if (!more && !_finished)
            {
                Finish();
            }
        }

        /// <summary>
        /// Records how long after process start the window was first seen minimized, and whether
        /// it was active or had input focus on any update tick before that. Keystrokes typed into
        /// the game window during that time reach the game.
        /// </summary>
        private void TrackFirstMinimize()
        {
            if (_facts.FirstMinimizedMs != null) return;
            if (WindowControl.IsMinimized())
            {
                _facts.FirstMinimizedMs = MillisecondsSinceProcessStart();
                _monitor.Log($"{LogPrefix} window first seen minimized: {_facts.DescribeMinimize()}", LogLevel.Info);
                return;
            }

            _facts.TicksBeforeFirstMinimize++;
            if (Game1.game1?.IsActive == true) _facts.ActiveBeforeFirstMinimize = true;
            if (WindowControl.HasInputFocus()) _facts.InputFocusBeforeFirstMinimize = true;
        }

        private void OnDayEnding(object sender, DayEndingEventArgs e)
        {
            // Creating the world runs one day transition of its own; only a day ending after the
            // world is ready means the run is heading toward the overnight save.
            if (!_dayEndingArmed)
            {
                _monitor.Log($"{LogPrefix} DayEnding during world setup (expected)", LogLevel.Trace);
                return;
            }
            Abort(DayEndingFailureId, "DayEnding fired after the world was ready; quitting before the overnight save");
        }

        private IEnumerable<object> Run()
        {
            // The window is minimized only once the world is ready: a minimize requested at the
            // title is undone when world setup applies the new game's display mode, and runs that
            // minimized at the title could not minimize the window again afterwards.
            KeepUpdatingWhileUnfocused();

            while (!(Game1.activeClickableMenu is TitleMenu && TitleMenu.ticksUntilLanguageLoad < 0))
            {
                KeepUpdatingWhileUnfocused();
                yield return null;
            }

            if (_arguments.Error != null)
            {
                Abort(ArgumentsFailureId, _arguments.Error);
                yield break;
            }
            if (_outputError != null)
            {
                Abort(OutputFailureId, _outputError);
                yield break;
            }

            _guards.VerifyInstalled();
            _guards.RunBehaviorTests();
            string guardReport = string.Join("; ", _guards.All.Select(guard => $"{guard.Name}: installed={guard.Installed} behavior={guard.Behavior} ({guard.Detail}{(guard.BehaviorDetail.Length > 0 ? "; " + guard.BehaviorDetail : "")})"));
            if (!_guards.AllPassed)
            {
                Abort(GuardsFailureId, $"guard verification failed, quitting from the title screen without creating a world: {guardReport}");
                yield break;
            }
            _monitor.Log($"{LogPrefix} guards verified: {guardReport}", LogLevel.Info);

            ApplyRequestedLanguage();
            if (_selected.Any(check => check.Scenario == SplitScreenScenario.Name))
            {
                if (_selected.Any(check => check.Id != CheckCatalog.HarnessGuardsActiveId && !check.Groups.Contains(CheckCatalog.MultiplayerGroup)))
                {
                    Abort(ArgumentsFailureId, "split-screen checks require a separate session");
                    yield break;
                }
                _facts.SplitScreen = new SplitScreenScenario();
                Game1.startingCabins = 1;
            }
            CreateUnsavedWorld();

            // Wait until the world setup day transition has finished and the farmer can act.
            while (!(Context.IsWorldReady && !Game1.newDay && Context.IsPlayerFree && !Game1.globalFade))
            {
                KeepUpdatingWhileUnfocused();
                yield return null;
            }

            Game1.saveOnNewDay = false;
            KeepUpdatingWhileUnfocused();
            _dayEndingArmed = true;
            _facts.DayEndingArmed = true;
            _worldReadyMs = MillisecondsSinceProcessStart();
            _sinceWorldReady = Stopwatch.StartNew();
            _watchdogMs = _selected.All(check => check.TimeoutMs > 0) ? _selected.Sum(check => (long)check.TimeoutMs) + WatchdogMarginMs : null;
            _monitor.Log($"{LogPrefix} READY world {_worldReadyMs}", LogLevel.Info);
            _monitor.Log($"{LogPrefix} watchdog: {(_watchdogMs == null ? "off, a selected check has no timeout" : $"{_watchdogMs}ms after world ready")}", LogLevel.Info);
            File.WriteAllBytes(Path.Combine(_outputDirectory, ReadyFileName), Array.Empty<byte>());

            // Ask periodically until SDL reports the window minimized, within the bound, in case
            // the game is still applying the new game's display mode.
            _facts.ActiveAtMinimizeRequest = Game1.game1?.IsActive;
            _facts.MinimizeRequestedMs = MillisecondsSinceProcessStart();
            _monitor.Log($"{LogPrefix} minimize requested {_facts.MinimizeRequestedMs}ms after process start (window active before the request: {_facts.ActiveAtMinimizeRequest?.ToString() ?? "unknown"})", LogLevel.Info);
            int waited = 0;
            string retryError = null;
            while (retryError == null && !WindowControl.IsMinimized() && waited < MinimizeWaitMaxTicks)
            {
                if (waited % MinimizeRetryIntervalTicks == 0)
                {
                    retryError = WindowControl.TryMinimize();
                }
                waited++;
                yield return null;
            }
            _monitor.Log($"{LogPrefix} window before the first check: {WindowControl.Describe()}", LogLevel.Info);

            for (int i = 0; i < _selected.Count; i++)
            {
                SmokeCheck check = _selected[i];
                SmokeCheck next = i + 1 < _selected.Count ? _selected[i + 1] : null;
                foreach (object step in RunCheck(check, next))
                {
                    yield return step;
                }

                if (_finished) yield break;
                if (check.Id == CheckCatalog.HarnessGuardsActiveId && _results[^1].Status != CheckStatus.Pass)
                {
                    Abort(GuardsFailureId, "guard verification failed after world setup");
                    yield break;
                }

                // The next check, or the final quit, starts on the following update tick.
                yield return null;
            }
        }

        /// <summary>
        /// Sets the language requested on the command line, at the title screen and before the
        /// world exists, through the same setter the game's language menu uses. The title screen
        /// then saves the new language to the startup preferences file, which the launcher
        /// restores after the run.
        /// </summary>
        private void ApplyRequestedLanguage()
        {
            _facts.LanguageBefore = LocalizedContentManager.CurrentLanguageCode;
            if (_arguments.Language == null) return;

            try
            {
                LocalizedContentManager.CurrentLanguageCode = _arguments.Language.Value;
            }
            catch (Exception ex)
            {
                _facts.LanguageError = $"{ex.GetType().Name}: {ex.Message}";
            }
            _facts.LanguageAfterApply = LocalizedContentManager.CurrentLanguageCode;
            _monitor.Log($"{LogPrefix} language set at the title screen: before={_facts.LanguageBefore} requested={_arguments.Language} actual={_facts.LanguageAfterApply}{(_facts.LanguageError == null ? "" : $" error={_facts.LanguageError}")}", LogLevel.Info);
        }

        /// <summary>
        /// Builds a new game in memory the same way the game's own debug quick start does, with
        /// saving on a new day turned off. Nothing is written to the saves folder.
        /// </summary>
        private void CreateUnsavedWorld()
        {
            Game1.game1.loadForNewGame();
            Game1.saveOnNewDay = false;

            // loadForNewGame replaces Game1.options with the stored defaults, so turn off the focus
            // pause again.
            KeepUpdatingWhileUnfocused();

            Game1.player.Name = PlayerName;
            Game1.player.farmName.Value = PlayerName;
            Game1.player.eventsSeen.Add("60367");
            Game1.player.currentLocation = Utility.getHomeOfFarmer(Game1.player);
            Game1.player.Position = new Vector2(9f, 9f) * 64f;
            Game1.player.isInBed.Value = true;
            Game1.player.mailReceived.Add("button_tut_1");
            Game1.player.mailReceived.Add("button_tut_2");
            Game1.NewDay(0f);
            Game1.exitActiveMenu();
            Game1.setGameMode(3);
            _monitor.Log($"{LogPrefix} unsaved new game started (saveOnNewDay={Game1.saveOnNewDay})", LogLevel.Info);
        }

        /// <summary>
        /// Turns off the game's pause while the window is unfocused, so the game keeps updating
        /// after it is minimized. SMAPI raises update ticks even while that pause is in effect, so
        /// the pre-world waits call this every tick in case the options object is replaced. The
        /// field is set directly and is never written to the options file.
        /// </summary>
        private static void KeepUpdatingWhileUnfocused()
        {
            if (Game1.options != null)
            {
                Game1.options.pauseWhenOutOfFocus = false;
            }
        }

        private IEnumerable<object> RunCheck(SmokeCheck check, SmokeCheck next)
        {
            CleanupList localCleanup = new();
            CleanupList cleanup = localCleanup;
            if (check.Scenario != null && !_scenarioCleanups.TryGetValue(check.Scenario, out cleanup))
            {
                cleanup = new CleanupList();
                _scenarioCleanups[check.Scenario] = cleanup;
            }
            var context = new CheckContext(check, _guards, _helper, _arguments, _facts, _input, cleanup, _outputDirectory);
            _currentCheck = check;
            _currentCheckWindowState = WindowControl.State();
            bool minimizedAtStart = WindowControl.IsMinimized();
            _currentCheckTimer = Stopwatch.StartNew();

            IEnumerator<object> body = null;
            try
            {
                body = check.Run(context).GetEnumerator();
            }
            catch (Exception ex)
            {
                context.Fail($"the check could not start: {ex.GetType().Name}: {ex.Message}");
            }

            while (context.Status == null)
            {
                if (check.TimeoutMs > 0 && _currentCheckTimer.ElapsedMilliseconds >= check.TimeoutMs)
                {
                    context.Fail($"timeout after {check.TimeoutMs}ms{(context.Progress == null ? "" : $" (last step: {context.Progress})")}");
                    break;
                }

                bool more;
                try
                {
                    more = body.MoveNext();
                }
                catch (Exception ex)
                {
                    _monitor.Log(ex.ToString(), LogLevel.Error);
                    context.Fail($"exception: {ex.GetType().Name}: {ex.Message}");
                    break;
                }

                if (!more)
                {
                    context.Fail("the check ended without reporting a result");
                    break;
                }
                if (context.Status != null) break;
                yield return null;
            }

            // Disposing the body runs the check's own finally blocks, also when it stopped early
            // with a result, an exception or a timeout.
            var done = new List<string>();
            var problems = new List<string>();
            try
            {
                body?.Dispose();
            }
            catch (Exception ex)
            {
                problems.Add($"the check's own cleanup failed: {ex.GetType().Name}: {ex.Message}");
            }

            // An abort during the check has already recorded it and written the summary.
            if (_finished) yield break;

            // Release every simulated input, then undo the check's changes. A scenario's changes
            // are undone after its last selected check.
            _input.ReleaseAll(done, problems);
            localCleanup.RunAll(done, problems);
            if (check.Scenario != null && next?.Scenario != check.Scenario)
            {
                cleanup.RunAll(done, problems);
                _scenarioCleanups.Remove(check.Scenario);
            }
            if (_input.Active)
            {
                problems.Add("simulated input is still in effect after cleanup");
            }

            CheckStatus status = context.Status.Value;
            string message = context.Message;
            if (!minimizedAtStart)
            {
                // Every check runs minimized; one that started with the window restored cannot pass.
                status = CheckStatus.Fail;
                message = Text.Join("the game window was not minimized when the check started", message);
            }
            if (done.Count > 0)
            {
                message = Text.Join(message, $"cleanup: {string.Join(", ", done)}");
            }
            if (problems.Count > 0)
            {
                message = Text.Join(message, $"cleanup problems: {string.Join("; ", problems)}");
                status = CheckStatus.Fail;
            }

            Record(check.Id, status, message, _currentCheckTimer.ElapsedMilliseconds, _currentCheckWindowState);
            _currentCheck = null;
        }

        private void Record(string id, CheckStatus status, string message, long durationMs, string windowState)
        {
            _results.Add(new CheckResult(id, status, message, durationMs, windowState));
            string text = (message ?? "").Replace("\r", " ").Replace("\n", " ");
            _monitor.Log($"{LogPrefix} {RunSummary.StatusText(status)} {id}: {text}", status == CheckStatus.Fail ? LogLevel.Warn : LogLevel.Info);
        }

        /// <summary>
        /// Stops the run early: reports the reason, fails the running check, skips the checks
        /// that did not run, writes an incomplete summary and quits the game.
        /// </summary>
        private void Abort(string failureId, string reason)
        {
            if (_finished) return;
            _finished = true;
            _dayEndingArmed = false;
            _facts.DayEndingArmed = false;
            ReleaseInputQuietly();

            string windowState = WindowControl.State();
            Record(failureId, CheckStatus.Fail, reason, 0, windowState);
            if (_currentCheck != null)
            {
                Record(_currentCheck.Id, CheckStatus.Fail, $"run aborted: {reason}", _currentCheckTimer.ElapsedMilliseconds, _currentCheckWindowState);
            }
            foreach (SmokeCheck check in _selected)
            {
                if (_results.Any(result => result.Id == check.Id)) continue;
                Record(check.Id, CheckStatus.Skip, "not run because the run was aborted", 0, windowState);
            }

            WriteSummary(complete: false, reason: $"{failureId}: {reason}");
            Quit();
        }

        private void Finish()
        {
            if (_finished) return;
            _finished = true;
            _dayEndingArmed = false;
            _facts.DayEndingArmed = false;
            WriteSummary(complete: true, reason: null);
            Quit();
        }

        private void WriteSummary(bool complete, string reason)
        {
            int passed = _results.Count(result => result.Status == CheckStatus.Pass);
            int failed = _results.Count(result => result.Status == CheckStatus.Fail);
            int skipped = _results.Count(result => result.Status == CheckStatus.Skip);
            string failedIds = string.Join(",", _results.Where(result => result.Status == CheckStatus.Fail).Select(result => result.Id));
            _monitor.Log($"{LogPrefix} SUMMARY total={_results.Count} passed={passed} failed={failed} skipped={skipped} refused={_refused.Count} failed_ids=[{failedIds}]", LogLevel.Info);

            if (_outputDirectory == null)
            {
                _monitor.Log($"{LogPrefix} {RunSummary.FileName} not written: no valid run id or output directory", LogLevel.Warn);
                return;
            }
            try
            {
                RunSummary.Write(_outputDirectory, _arguments.RunId, complete, reason, _worldReadyMs, MillisecondsSinceProcessStart(), _guards.All, _results, _refused, _facts.Screenshots);
            }
            catch (Exception ex)
            {
                _monitor.Log($"{LogPrefix} {RunSummary.FileName} could not be written: {ex.GetType().Name}: {ex.Message}", LogLevel.Error);
            }
        }

        /// <summary>Releases simulated input on an early stop, where no check cleanup runs.</summary>
        private void ReleaseInputQuietly()
        {
            try
            {
                _input.ReleaseAll(new List<string>(), new List<string>());
            }
            catch (Exception ex)
            {
                _monitor.Log($"{LogPrefix} releasing simulated input failed: {ex.GetType().Name}: {ex.Message}", LogLevel.Warn);
            }
        }

        private void Quit()
        {
            if (_exitRequested) return;
            _exitRequested = true;
            Game1.game1.Exit();
        }
    }
}
