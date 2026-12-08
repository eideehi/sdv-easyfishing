using System.Collections.Generic;
using System.Linq;

namespace EideeEasyFishing.SmokeTest
{
    /// <summary>Every check the smoke mod knows, and how a requested list selects among them.</summary>
    /// <remarks>
    /// The launcher reads this file to compute the checks a session selects, so keep each
    /// catalog entry on one line in the form
    /// <c>new SmokeCheck(IdConstant, new[] { TagConstant, ... }, explicitOnly, timeoutMs, scenario, Body)</c>
    /// and keep ids and tags as string constants of this class.
    /// </remarks>
    internal static class CheckCatalog
    {
        public const string HarnessGroup = "harness";
        public const string CastGroup = "cast";
        public const string WorldRecastGroup = "world-recast";
        public const string FairGroup = "fair";
        public const string IceGroup = "ice";
        public const string SelftestGroup = "selftest";

        public const string HarnessGuardsActiveId = "harness_guards_active";
        public const string SelftestTimeoutId = "selftest_timeout";
        public const string HarnessLanguageAppliedId = "harness_language_applied";
        public const string CastDriverLandsPartialPowerId = "cast_driver_lands_partial_power";
        public const string WorldFirstCastAndCatchId = "world_first_cast_and_catch";
        public const string FairFirstCastAndCatchId = "fair_first_cast_and_catch";
        public const string FairContestSceneCapturedId = "fair_contest_scene_captured";
        public const string IceFirstCastAndCatchId = "ice_first_cast_and_catch";
        public const string IceContestSceneCapturedId = "ice_contest_scene_captured";
        public const string SelftestHangId = "selftest_hang";

        private const string NoScenario = null;

        private static readonly string[] GroupTags = { HarnessGroup, CastGroup, WorldRecastGroup, FairGroup, IceGroup, SelftestGroup };

        // Catalog order is run order. The timeout self-test runs early so a run can show that the
        // checks after a timed-out one still run.
        public static readonly IReadOnlyList<SmokeCheck> All = new[]
        {
            new SmokeCheck(HarnessGuardsActiveId, new[] { HarnessGroup }, false, 5000, NoScenario, HarnessChecks.GuardsActive),
            new SmokeCheck(SelftestTimeoutId, new[] { SelftestGroup }, true, 2000, NoScenario, HarnessChecks.SelftestTimeout),
            new SmokeCheck(HarnessLanguageAppliedId, new[] { HarnessGroup }, false, 5000, NoScenario, HarnessChecks.LanguageApplied),
            new SmokeCheck(CastDriverLandsPartialPowerId, new[] { HarnessGroup, CastGroup }, false, 60000, NoScenario, HarnessChecks.CastDriverLandsPartialPower),
            new SmokeCheck(WorldFirstCastAndCatchId, new[] { WorldRecastGroup }, false, 90000, RecastChecks.WorldScenario, RecastChecks.WorldFirstCastAndCatch),
            new SmokeCheck(FairFirstCastAndCatchId, new[] { FairGroup }, false, 120000, RecastChecks.FairScenario, RecastChecks.FairFirstCastAndCatch),
            new SmokeCheck(FairContestSceneCapturedId, new[] { FairGroup }, false, 30000, RecastChecks.FairScenario, RecastChecks.FairSceneCaptured),
            new SmokeCheck(IceFirstCastAndCatchId, new[] { IceGroup }, false, 150000, RecastChecks.IceScenario, RecastChecks.IceFirstCastAndCatch),
            new SmokeCheck(IceContestSceneCapturedId, new[] { IceGroup }, false, 30000, RecastChecks.IceScenario, RecastChecks.IceSceneCaptured),
            new SmokeCheck(SelftestHangId, new[] { SelftestGroup }, true, SmokeCheck.NoTimeout, NoScenario, HarnessChecks.Hang)
        };

        /// <summary>
        /// Resolves the requested check ids and group tags into the checks to run, in catalog
        /// order. The guard and window state check always runs first, so every run proves its
        /// safety state before anything else. Tokens that are neither a check id nor a group tag
        /// are returned as refused.
        /// </summary>
        public static IReadOnlyList<SmokeCheck> Select(IReadOnlyList<string> tokens, out IReadOnlyList<string> refused)
        {
            var selected = new HashSet<string> { HarnessGuardsActiveId };
            var unknown = new List<string>();
            foreach (string token in tokens)
            {
                SmokeCheck byId = All.FirstOrDefault(check => check.Id == token);
                if (byId != null)
                {
                    selected.Add(byId.Id);
                }
                else if (GroupTags.Contains(token))
                {
                    foreach (SmokeCheck check in All.Where(check => check.Groups.Contains(token) && !check.RequiresExplicitSelection))
                    {
                        selected.Add(check.Id);
                    }
                }
                else
                {
                    unknown.Add(token);
                }
            }

            refused = unknown;
            return All.Where(check => selected.Contains(check.Id)).ToList();
        }
    }
}
