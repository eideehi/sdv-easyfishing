using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace EideeEasyFishing.SmokeTest
{
    /// <summary>Writes the machine-readable <c>summary.json</c> the launcher collects after the run.</summary>
    internal static class RunSummary
    {
        public const string FileName = "summary.json";

        public static string StatusText(CheckStatus status)
        {
            return status switch
            {
                CheckStatus.Pass => "PASS",
                CheckStatus.Fail => "FAIL",
                _ => "SKIP"
            };
        }

        /// <summary>
        /// Writes the summary through a temporary file and a rename, so a reader never sees a
        /// half-written file.
        /// </summary>
        public static void Write(
            string directory,
            string runId,
            bool complete,
            string reason,
            long? worldReadyMs,
            long totalMs,
            IEnumerable<GuardResult> guards,
            IEnumerable<CheckResult> checks,
            IEnumerable<string> refused,
            IEnumerable<string> screenshots)
        {
            var guardObjects = new Dictionary<string, object>();
            foreach (GuardResult guard in guards)
            {
                guardObjects[guard.Name] = new Dictionary<string, object>
                {
                    ["installed"] = guard.Installed,
                    ["behavior"] = guard.Behavior,
                    ["detail"] = guard.Detail,
                    ["behaviorDetail"] = guard.BehaviorDetail
                };
            }

            var summary = new Dictionary<string, object>
            {
                ["runId"] = runId,
                ["complete"] = complete,
                ["reason"] = reason,
                ["worldReadyMs"] = worldReadyMs,
                ["totalMs"] = totalMs,
                ["guards"] = guardObjects,
                ["checks"] = checks.Select(check => new Dictionary<string, object>
                {
                    ["id"] = check.Id,
                    ["status"] = StatusText(check.Status),
                    ["message"] = check.Message,
                    ["durationMs"] = check.DurationMs,
                    ["windowState"] = check.WindowState
                }).ToList(),
                ["refused"] = refused.ToList(),
                ["screenshots"] = screenshots.ToList()
            };

            string path = Path.Combine(directory, FileName);
            string temporaryPath = path + ".tmp";
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(summary, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporaryPath, path, overwrite: true);
        }
    }
}
