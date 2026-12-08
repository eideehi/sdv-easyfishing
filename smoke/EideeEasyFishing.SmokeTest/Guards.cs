using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using StardewModdingAPI;
using StardewValley;
using StardewValley.SDKs;

namespace EideeEasyFishing.SmokeTest
{
    /// <summary>The installation and behavior result of one guard, as reported in the summary.</summary>
    internal sealed class GuardResult
    {
        public const string BehaviorPass = "pass";
        public const string BehaviorFail = "fail";
        public const string BehaviorNotTested = "not-tested";

        public GuardResult(string name)
        {
            Name = name;
        }

        public string Name { get; }
        public bool Installed { get; set; }
        public string Behavior { get; set; } = BehaviorNotTested;
        public string Detail { get; set; } = "";
        public string BehaviorDetail { get; set; } = "";

        public bool Passed => Installed && Behavior != BehaviorFail;
    }

    /// <summary>
    /// Keeps a smoke run from writing a save or unlocking an achievement. Saves are blocked by a
    /// prefix on <c>SaveGame.Save</c>, achievements by prefixes on the Steam and GOG Galaxy SDK
    /// helpers, and a day ending after the world is ready aborts the run.
    /// </summary>
    internal sealed class Guards
    {
        private const string SaveGameTypeName = "StardewValley.SaveGame";
        private const string SteamHelperTypeName = "StardewValley.SDKs.Steam.SteamHelper";
        private const string GalaxyHelperTypeName = "StardewValley.SDKs.GogGalaxy.GalaxyHelper";
        private const string AchievementMethodName = "GetAchievement";
        private const string SimulatedMissingMember = "StardewValley.SaveGame.SmokeSelftestMissingMember";

        // An id that matches no real achievement, so even a broken guard cannot unlock anything
        // when the behavior test calls the SDK with it.
        private const string ProbeAchievementId = "eef_smoke_guard_probe";

        private static Guards _instance;

        private readonly IMonitor _monitor;
        private readonly string _harmonyId;
        private readonly Action<string> _onSaveAttempt;

        private MethodInfo _saveMethod;
        private MethodInfo _steamAchievementMethod;
        private MethodInfo _galaxyAchievementMethod;
        private bool _dayEndingSubscribed;
        private bool _behaviorTestRunning;
        private int _blockedSaves;
        private int _blockedAchievements;
        private string _lastBlockedAchievement;

        public Guards(IMonitor monitor, string harmonyId, Action<string> onSaveAttempt)
        {
            _monitor = monitor;
            _harmonyId = harmonyId;
            _onSaveAttempt = onSaveAttempt;
        }

        public GuardResult Save { get; } = new("saveGameSave");
        public GuardResult SteamAchievement { get; } = new("steamAchievement");
        public GuardResult GalaxyAchievement { get; } = new("galaxyAchievement");
        public GuardResult DayEnding { get; } = new("dayEndingAbort");

        /// <summary>How many save calls the save guard has blocked, its own behavior test included.</summary>
        public int BlockedSaves => _blockedSaves;

        /// <summary>Present only when the selftest flag asks guard verification to fail.</summary>
        public GuardResult SimulatedMissing { get; private set; }

        public IEnumerable<GuardResult> All
        {
            get
            {
                yield return Save;
                yield return SteamAchievement;
                yield return GalaxyAchievement;
                yield return DayEnding;
                if (SimulatedMissing != null) yield return SimulatedMissing;
            }
        }

        public bool AllPassed => All.All(guard => guard.Passed);

        /// <summary>Installs the Harmony prefixes. Called from the mod's entry point, before the title screen.</summary>
        public void Install(Harmony harmony)
        {
            _instance = this;
            _saveMethod = PatchPrefix(harmony, Save, SaveGameTypeName, nameof(SaveGame.Save), Type.EmptyTypes, nameof(BlockSavePrefix));
            _steamAchievementMethod = PatchPrefix(harmony, SteamAchievement, SteamHelperTypeName, AchievementMethodName, new[] { typeof(string) }, nameof(BlockAchievementPrefix));
            _galaxyAchievementMethod = PatchPrefix(harmony, GalaxyAchievement, GalaxyHelperTypeName, AchievementMethodName, new[] { typeof(string) }, nameof(BlockAchievementPrefix));
        }

        /// <summary>Records that the run's day-ending abort handler is subscribed.</summary>
        public void MarkDayEndingSubscribed()
        {
            _dayEndingSubscribed = true;
        }

        /// <summary>Makes verification report one missing member, to prove that a guard failure stops the run.</summary>
        public void SimulateMissingMember()
        {
            SimulatedMissing = new GuardResult("selftestSimulatedMember")
            {
                Installed = false,
                Detail = $"missing member {SimulatedMissingMember} (simulated by {RunArguments.SelftestGuardFailFlag})"
            };
        }

        /// <summary>Re-reads the installed patches and the handler subscription into the results.</summary>
        public void VerifyInstalled()
        {
            CheckPrefix(Save, _saveMethod, nameof(BlockSavePrefix));
            CheckPrefix(SteamAchievement, _steamAchievementMethod, nameof(BlockAchievementPrefix));
            CheckPrefix(GalaxyAchievement, _galaxyAchievementMethod, nameof(BlockAchievementPrefix));
            DayEnding.Installed = _dayEndingSubscribed;
            DayEnding.Detail = _dayEndingSubscribed ? "DayEnding handler subscribed" : "DayEnding handler not subscribed";
        }

        /// <summary>
        /// Proves the save and achievement guards block calls. Run at the title screen, before any
        /// world exists. Neither test can write anything even when a guard is broken: the save
        /// method is an iterator that does no work until enumerated, and the achievement id does
        /// not exist.
        /// </summary>
        public void RunBehaviorTests()
        {
            TestSaveBehavior();
            TestAchievementBehavior();
        }

        private void TestSaveBehavior()
        {
            if (_saveMethod == null)
            {
                Save.Behavior = GuardResult.BehaviorFail;
                Save.BehaviorDetail = "not tested because the save prefix is not installed";
                return;
            }

            int before = _blockedSaves;
            IEnumerator<int> returned;
            _behaviorTestRunning = true;
            try
            {
                // Never enumerate the returned enumerator. SaveGame.Save is an iterator method, so
                // if the prefix did not run, the game's save code has not started and the
                // unstarted enumerator is simply dropped.
                returned = SaveGame.Save();
            }
            catch (Exception ex)
            {
                Save.Behavior = GuardResult.BehaviorFail;
                Save.BehaviorDetail = $"calling SaveGame.Save() threw {ex.GetType().Name}: {ex.Message}";
                return;
            }
            finally
            {
                _behaviorTestRunning = false;
            }

            int blocked = _blockedSaves - before;
            bool ok = ReferenceEquals(returned, BlockedSaveEnumerator.Instance) && blocked == 1;
            Save.Behavior = ok ? GuardResult.BehaviorPass : GuardResult.BehaviorFail;
            Save.BehaviorDetail = ok
                ? "SaveGame.Save() returned the guard's empty enumerator and recorded one blocked save"
                : $"SaveGame.Save() returned {(returned == null ? "null" : returned.GetType().FullName)} and recorded {blocked} blocked saves (expected the guard's empty enumerator and 1)";
        }

        private void TestAchievementBehavior()
        {
            PropertyInfo sdkProperty = typeof(Program).GetProperty("sdk", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            if (sdkProperty?.GetValue(null) is not SDKHelper sdk)
            {
                const string missing = "missing member StardewValley.Program.sdk, so the active SDK could not be tested";
                SteamAchievement.Behavior = GuardResult.BehaviorFail;
                SteamAchievement.BehaviorDetail = missing;
                GalaxyAchievement.Behavior = GuardResult.BehaviorFail;
                GalaxyAchievement.BehaviorDetail = missing;
                return;
            }

            string sdkType = sdk.GetType().FullName;
            GuardResult target = sdkType switch
            {
                SteamHelperTypeName => SteamAchievement,
                GalaxyHelperTypeName => GalaxyAchievement,
                _ => null
            };
            if (target == null)
            {
                string unguarded = $"the active SDK is {sdkType}, which has no achievement guard";
                SteamAchievement.Behavior = GuardResult.BehaviorFail;
                SteamAchievement.BehaviorDetail = unguarded;
                GalaxyAchievement.Behavior = GuardResult.BehaviorFail;
                GalaxyAchievement.BehaviorDetail = unguarded;
                return;
            }

            GuardResult other = ReferenceEquals(target, SteamAchievement) ? GalaxyAchievement : SteamAchievement;
            other.BehaviorDetail = $"behavior not tested because the active SDK is {sdkType}";

            int before = _blockedAchievements;
            try
            {
                sdk.GetAchievement(ProbeAchievementId);
            }
            catch (Exception ex)
            {
                target.Behavior = GuardResult.BehaviorFail;
                target.BehaviorDetail = $"calling {sdkType}.{AchievementMethodName} threw {ex.GetType().Name}: {ex.Message}";
                return;
            }

            int blocked = _blockedAchievements - before;
            bool ok = blocked == 1 && _lastBlockedAchievement == ProbeAchievementId;
            target.Behavior = ok ? GuardResult.BehaviorPass : GuardResult.BehaviorFail;
            target.BehaviorDetail = ok
                ? $"{sdkType}.{AchievementMethodName}(\"{ProbeAchievementId}\") recorded one blocked call"
                : $"{sdkType}.{AchievementMethodName}(\"{ProbeAchievementId}\") recorded {blocked} blocked calls (expected 1)";
        }

        private MethodInfo PatchPrefix(Harmony harmony, GuardResult result, string typeName, string methodName, Type[] parameters, string prefixName)
        {
            Type type = AccessTools.TypeByName(typeName);
            MethodInfo method = type == null ? null : AccessTools.DeclaredMethod(type, methodName, parameters);
            if (method == null)
            {
                result.Installed = false;
                result.Detail = $"missing member {typeName}.{methodName}";
                return null;
            }

            try
            {
                harmony.Patch(method, prefix: new HarmonyMethod(AccessTools.DeclaredMethod(typeof(Guards), prefixName)));
            }
            catch (Exception ex)
            {
                result.Installed = false;
                result.Detail = $"patching {typeName}.{methodName} failed: {ex.GetType().Name}: {ex.Message}";
                return null;
            }

            CheckPrefix(result, method, prefixName);
            return method;
        }

        private void CheckPrefix(GuardResult result, MethodInfo method, string prefixName)
        {
            if (method == null) return;
            MethodInfo prefix = AccessTools.DeclaredMethod(typeof(Guards), prefixName);
            bool present = Harmony.GetPatchInfo(method)?.Prefixes.Any(patch => patch.owner == _harmonyId && patch.PatchMethod == prefix) == true;
            result.Installed = present;
            result.Detail = present
                ? $"prefix on {method.DeclaringType?.FullName}.{method.Name} installed"
                : $"prefix on {method.DeclaringType?.FullName}.{method.Name} not found in the method's patch info";
        }

        private static bool BlockSavePrefix(ref IEnumerator<int> __result)
        {
            __result = BlockedSaveEnumerator.Instance;
            Guards guards = _instance;
            if (guards == null) return false;

            guards._blockedSaves++;
            if (!guards._behaviorTestRunning)
            {
                guards._onSaveAttempt?.Invoke("SaveGame.Save was called; the save was blocked");
            }
            return false;
        }

        private static bool BlockAchievementPrefix(string achieve)
        {
            Guards guards = _instance;
            if (guards != null)
            {
                guards._blockedAchievements++;
                guards._lastBlockedAchievement = achieve;
                guards._monitor.Log($"[EEF Smoke] blocked achievement '{achieve}'", LogLevel.Info);
            }
            return false;
        }

        /// <summary>
        /// The enumerator returned in place of a real save. It yields nothing, so a caller such as
        /// SaveGameMenu never sees a completed save.
        /// </summary>
        private sealed class BlockedSaveEnumerator : IEnumerator<int>
        {
            public static readonly BlockedSaveEnumerator Instance = new();

            public int Current => 0;

            object IEnumerator.Current => Current;

            public bool MoveNext()
            {
                return false;
            }

            public void Reset()
            {
            }

            public void Dispose()
            {
            }
        }
    }
}
