using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using StardewValley;

namespace EideeEasyFishing.SmokeTest
{
    /// <summary>The smoke-run options read from the game's command line.</summary>
    internal sealed class RunArguments
    {
        public const string RunFlag = "--eef-smoke-run";
        public const string RunIdFlag = "--eef-smoke-run-id";
        public const string SelftestGuardFailFlag = "--eef-smoke-selftest-guard-fail";
        public const string LanguageFlag = "--eef-smoke-lang";

        // The game languages a run may select, keyed by the game's own language code names.
        private static readonly IReadOnlyDictionary<string, LocalizedContentManager.LanguageCode> Languages = new Dictionary<string, LocalizedContentManager.LanguageCode>
        {
            ["en"] = LocalizedContentManager.LanguageCode.en,
            ["ja"] = LocalizedContentManager.LanguageCode.ja,
            ["zh"] = LocalizedContentManager.LanguageCode.zh
        };

        // The run id names the output folder, so it is limited to plain ASCII file-name characters.
        // It must start with a letter or digit and must not end with a dot, so it can never be "."
        // or ".." or a name that Windows silently shortens by trimming trailing dots.
        private static readonly Regex RunIdPattern = new("^[A-Za-z0-9][A-Za-z0-9._-]{0,99}\\z", RegexOptions.CultureInvariant);

        private RunArguments()
        {
        }

        /// <summary>Whether <c>--eef-smoke-run</c> is on the command line at all.</summary>
        public bool IsActive { get; private set; }

        /// <summary>The check ids and group tags requested by the run, in command-line order.</summary>
        public IReadOnlyList<string> RequestedTokens { get; private set; } = Array.Empty<string>();

        /// <summary>The validated run id, or null when it is missing or invalid.</summary>
        public string RunId { get; private set; }

        /// <summary>Whether guard verification must report a simulated missing member.</summary>
        public bool SimulateGuardFailure { get; private set; }

        /// <summary>
        /// The game language to set at the title screen before the world is created, or null to
        /// keep the language the install starts with.
        /// </summary>
        public LocalizedContentManager.LanguageCode? Language { get; private set; }

        /// <summary>Why the arguments cannot start a run, or null when they can.</summary>
        public string Error { get; private set; }

        public static RunArguments Parse(string[] args)
        {
            var result = new RunArguments();
            string list = null;
            bool listMissing = false;
            string runId = null;
            bool runIdMissing = false;
            string language = null;
            bool languageGiven = false;

            for (int i = 0; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case RunFlag:
                        result.IsActive = true;
                        if (TryReadValue(args, i, out list))
                        {
                            i++;
                        }
                        else
                        {
                            listMissing = true;
                        }
                        break;

                    case RunIdFlag:
                        if (TryReadValue(args, i, out runId))
                        {
                            i++;
                        }
                        else
                        {
                            runIdMissing = true;
                        }
                        break;

                    case SelftestGuardFailFlag:
                        result.SimulateGuardFailure = true;
                        break;

                    case LanguageFlag:
                        languageGiven = true;
                        if (TryReadValue(args, i, out language))
                        {
                            i++;
                        }
                        break;
                }
            }

            if (!result.IsActive) return result;

            var tokens = new List<string>();
            if (list != null)
            {
                foreach (string token in list.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (!tokens.Contains(token))
                    {
                        tokens.Add(token);
                    }
                }
            }
            result.RequestedTokens = tokens;

            if (runId != null && RunIdPattern.IsMatch(runId) && !runId.EndsWith('.'))
            {
                result.RunId = runId;
            }

            bool languageValid = false;
            if (languageGiven && language != null && Languages.TryGetValue(language, out LocalizedContentManager.LanguageCode code))
            {
                result.Language = code;
                languageValid = true;
            }

            if (listMissing || tokens.Count == 0)
            {
                result.Error = $"{RunFlag} needs a comma-separated list of check ids or group tags";
            }
            else if (runIdMissing || runId == null)
            {
                result.Error = $"{RunIdFlag} is required";
            }
            else if (result.RunId == null)
            {
                result.Error = $"{RunIdFlag} '{runId}' is invalid (allowed: ASCII letters, digits, '.', '_', '-'; must start with a letter or digit, must not end with '.', at most 100 characters)";
            }
            else if (languageGiven && !languageValid)
            {
                result.Error = $"{LanguageFlag} needs one of {string.Join(", ", Languages.Keys)} (got {(language == null ? "no value" : $"'{language}'")})";
            }

            return result;
        }

        private static bool TryReadValue(string[] args, int flagIndex, out string value)
        {
            int valueIndex = flagIndex + 1;
            if (valueIndex < args.Length && !args[valueIndex].StartsWith("--", StringComparison.Ordinal))
            {
                value = args[valueIndex];
                return true;
            }
            value = null;
            return false;
        }
    }
}
