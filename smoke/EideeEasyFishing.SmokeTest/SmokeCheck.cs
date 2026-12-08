using System;
using System.Collections.Generic;
using System.Linq;
using StardewModdingAPI;

namespace EideeEasyFishing.SmokeTest
{
    internal enum CheckStatus
    {
        Pass,
        Fail,
        Skip
    }

    /// <summary>One smoke check. Its body is a coroutine the runner advances once per update tick.</summary>
    internal sealed class SmokeCheck
    {
        /// <summary>The timeout value of a check that may run until the launcher's deadline.</summary>
        public const int NoTimeout = 0;

        public SmokeCheck(string id, IReadOnlyList<string> groups, bool requiresExplicitSelection, int timeoutMs, string scenario, Func<CheckContext, IEnumerable<object>> run)
        {
            Id = id;
            Groups = groups;
            RequiresExplicitSelection = requiresExplicitSelection;
            TimeoutMs = timeoutMs;
            Scenario = scenario;
            Run = run;
        }

        public string Id { get; }

        /// <summary>The group tags that select this check.</summary>
        public IReadOnlyList<string> Groups { get; }

        /// <summary>Whether a group tag is not enough and the check id itself must be listed.</summary>
        public bool RequiresExplicitSelection { get; }

        /// <summary>
        /// How long the check may run before it is reported as FAIL <c>timeout</c>, or
        /// <see cref="NoTimeout"/>.
        /// </summary>
        public int TimeoutMs { get; }

        /// <summary>
        /// The scenario this check shares with its neighbours in the catalog (one festival
        /// contest, for example), or null when the check stands alone. State a check of a
        /// scenario changes is restored after the last selected check of that scenario; state a
        /// standalone check changes is restored right after it.
        /// </summary>
        public string Scenario { get; }

        /// <summary>
        /// The check body. It reports its outcome through the context and yields to wait one
        /// update tick; waits must be conditions on game state, never fixed delays.
        /// </summary>
        public Func<CheckContext, IEnumerable<object>> Run { get; }
    }

    /// <summary>Undo steps for state a check changed, run in reverse order after the check.</summary>
    internal sealed class CleanupList
    {
        private readonly List<(string What, Func<string> Undo)> _steps = new();

        public bool IsEmpty => _steps.Count == 0;

        /// <summary>Adds an undo step. The step returns a problem description, or null when it worked.</summary>
        public void Add(string what, Func<string> undo)
        {
            _steps.Add((what, undo));
        }

        /// <summary>Runs every step, newest first, and clears the list.</summary>
        public void RunAll(List<string> done, List<string> problems)
        {
            for (int i = _steps.Count - 1; i >= 0; i--)
            {
                (string what, Func<string> undo) = _steps[i];
                string problem;
                try
                {
                    problem = undo();
                }
                catch (Exception ex)
                {
                    problem = $"{ex.GetType().Name}: {ex.Message}";
                }

                if (problem == null)
                {
                    done.Add(what);
                }
                else
                {
                    problems.Add($"{what}: {problem}");
                }
            }
            _steps.Clear();
        }
    }

    /// <summary>What a running check can see and how it reports its outcome.</summary>
    internal sealed class CheckContext
    {
        public CheckContext(SmokeCheck check, Guards guards, IModHelper helper, RunArguments arguments, RunFacts facts, InputDriver input, CleanupList cleanup, string outputDirectory)
        {
            Check = check;
            Guards = guards;
            Helper = helper;
            Arguments = arguments;
            Facts = facts;
            Input = input;
            Cleanup = cleanup;
            OutputDirectory = outputDirectory;
        }

        public SmokeCheck Check { get; }

        public Guards Guards { get; }

        public IModHelper Helper { get; }

        public RunArguments Arguments { get; }

        public RunFacts Facts { get; }

        /// <summary>The simulated input of this run. The runner releases all of it after every check.</summary>
        public InputDriver Input { get; }

        /// <summary>
        /// Where the check registers how to undo the config values and game state it changes.
        /// For a check of a scenario this is the scenario's list.
        /// </summary>
        public CleanupList Cleanup { get; }

        /// <summary>The run's output folder, for screenshots.</summary>
        public string OutputDirectory { get; }

        public CheckStatus? Status { get; private set; }

        public string Message { get; private set; } = "";

        /// <summary>The last step the check reported, included in a timeout message.</summary>
        public string Progress { get; private set; }

        /// <summary>Records the step the check is on, so a timeout says where it stopped.</summary>
        public void Note(string progress)
        {
            Progress = progress;
        }

        /// <summary>
        /// The mod under test, found once per run. Returns null and sets the error when it
        /// cannot be reached.
        /// </summary>
        public ModAccess Mod(out string error)
        {
            if (Facts.Mod == null && Facts.ModError == null)
            {
                Facts.Mod = ModAccess.Find(Helper, out string findError);
                Facts.ModError = findError;
            }
            error = Facts.ModError;
            return Facts.Mod;
        }

        public void Pass(string message)
        {
            Report(CheckStatus.Pass, message);
        }

        public void Fail(string message)
        {
            Report(CheckStatus.Fail, message);
        }

        public void Skip(string message)
        {
            Report(CheckStatus.Skip, message);
        }

        // The first outcome wins, so a later report cannot turn a FAIL into a PASS.
        private void Report(CheckStatus status, string message)
        {
            if (Status != null) return;
            Status = status;
            Message = message ?? "";
        }
    }

    /// <summary>The recorded outcome of one check, as written to the summary.</summary>
    internal sealed class CheckResult
    {
        public CheckResult(string id, CheckStatus status, string message, long durationMs, string windowState)
        {
            Id = id;
            Status = status;
            Message = message;
            DurationMs = durationMs;
            WindowState = windowState;
        }

        public string Id { get; }
        public CheckStatus Status { get; }
        public string Message { get; }
        public long DurationMs { get; }
        public string WindowState { get; }
    }

    /// <summary>Joins message parts with the separator used in check messages, skipping empty ones.</summary>
    internal static class Text
    {
        public static string Join(params string[] parts)
        {
            return string.Join(" | ", parts.Where(part => !string.IsNullOrEmpty(part)));
        }
    }
}
