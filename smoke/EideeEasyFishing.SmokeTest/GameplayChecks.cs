using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using StardewModdingAPI;
using StardewValley;
using StardewValley.Menus;
using StardewValley.Tools;

namespace EideeEasyFishing.SmokeTest
{
    /// <summary>One catch made for a check: what was caught and how it was pulled in.</summary>
    internal sealed class CatchObservation
    {
        public bool Ok { get; set; }
        public string Detail { get; set; } = "";
        public string FishId { get; set; }
        public int Quality { get; set; }
        public int Count { get; set; }
        public PullRecord Pull { get; set; }
        public bool Junk { get; set; }

        public string Describe() => $"fish={FishId} quality={Quality} junk={Junk} {Pull?.Describe() ?? "no pull recorded"}";
    }

    /// <summary>A short manual cast made for a check, and the cast monitor's record of it.</summary>
    internal sealed class LandedCast
    {
        public bool Ok { get; set; }
        public string Detail { get; set; } = "";
        public CastRecord Record { get; set; }
    }

    /// <summary>An automatic recast loop armed at the Beach for a stop or cancel check.</summary>
    internal sealed class ArmedLoop
    {
        public bool Ok { get; set; }
        public string Problem { get; set; } = "";
        public CastRecord Manual { get; set; }
    }

    /// <summary>A minigame catch with treasure, still held up and not yet put away.</summary>
    internal sealed class HeldCatch
    {
        public FishingRod Rod { get; set; }
        public string Problem { get; set; }
    }

    /// <summary>
    /// Normal-fishing gameplay checks: the recast loop, its stop conditions, cancel inputs,
    /// and the treasure and toggle-key regressions.
    /// </summary>
    internal static class GameplayChecks
    {
        private const float ShortCastPower = 0.5f;
        private const int CatchTimeoutMs = 30000;
        private const int PutAwayTimeoutMs = 15000;
        private const int AutomaticCastTimeoutMs = 20000;
        private const int StopTimeoutMs = 30000;
        private const int MoveTimeoutMs = 20000;
        private const int ClearTimeoutMs = 5000;
        private const int ClockTimeoutMs = 20000;
        private const int LastStopTime = 2550;
        private const int MaxCatchAttempts = 6;
        private const string MagicBaitId = "(O)908";

        // From the Beach pier spot facing up, a cast at the minimum distance lands on the pier's
        // planks (83,38). A cast released at this power, or a little above it, flies that minimum
        // distance at any fishing level.
        private const float OffWaterCastPower = 0.2f;
        private const int MinimumCastDistancePx = 128;
        private const int ObserveOffWaterMs = 10000;

        private const string AutoRecastRodField = "_autoRecastRod";
        private const string KeysField = "_keys";
        private const string ToggleKeyProperty = "ToggleMod";

        private const string StaminaNoticeKey = "message.auto-recast.stopped.stamina";
        private const string TimeNoticeKey = "message.auto-recast.stopped.time";
        private const string NoWaterNoticeKey = "message.auto-recast.stopped.no-water";
        private const string ManualNoticeKey = "message.auto-recast.stopped.manual";

        /// <summary>Check the count passed to the game and the one used to create the item.</summary>
        public static IEnumerable<object> PlayedCatchCounts(CheckContext context)
        {
            ModAccess mod = context.Mod(out string error);
            if (mod == null || CastMonitor.PullInstallError != null)
            {
                context.Fail(error ?? CastMonitor.PullInstallError);
                yield break;
            }
            if (!Prepare(context, mod, new (string, object)[]
            {
                ("AutoRecast", false), ("HitAutomatically", true), ("BiteFaster", true), ("SkipMinigame", false),
                ("AlwaysMagicBait", true), ("AlwaysCuriosityLure", true), ("AlwaysCaughtDoubleFish", true),
                ("CaughtDoubleFishOnAnyBait", true), ("AutoCollectFishingTreasure", true)
            })) yield break;

            var notes = new List<string>();
            foreach ((string baitId, int expected) in new[] { ("(O)ChallengeBait", 3), ("(O)685", 2) })
            {
                var rod = ItemRegistry.Create<FishingRod>("(T)IridiumRod");
                var bait = ItemRegistry.Create<StardewValley.Object>(baitId, MaxCatchAttempts + 1);
                var tackle = ItemRegistry.Create<StardewValley.Object>("(O)695");
                rod.attachments[0] = bait;
                rod.attachments[1] = tackle;
                Game1.player.Items[Game1.player.CurrentToolIndex] = rod;

                bool caught = false;
                for (int attempt = 0; attempt < MaxCatchAttempts && !caught; attempt++)
                {
                    bool sawBar = false;
                    bool originalTackle = false;
                    var result = new CatchObservation();
                    foreach (object step in CatchOnce(context, result, bar =>
                    {
                        sawBar = true;
                        originalTackle = bar.bobbers.Contains(tackle.QualifiedItemId);
                        WinMinigame(bar, perfect: true);
                    })) yield return step;
                    int count = sawBar ? expected : 1;
                    notes.Add($"{baitId} bar={sawBar} tackle={originalTackle} count={result.Count} {result.Describe()}");
                    if (!result.Ok || result.Pull?.Count != count || result.Count != count ||
                        (sawBar && !originalTackle) || rod.GetBait() != bait || rod.attachments[1] != tackle ||
                        bait.Stack != MaxCatchAttempts - attempt)
                    {
                        context.Fail(Text.Join($"expected {count} and original attachments after one bait use. {result.Detail}", string.Join("; ", notes)));
                        yield break;
                    }
                    caught = sawBar;
                }
                if (!caught)
                {
                    context.Fail($"no minigame with {baitId}: {string.Join("; ", notes)}");
                    yield break;
                }
            }
            context.Pass(string.Join("; ", notes));
        }

        /// <summary>
        /// After one manual cast and its catch at the Beach, at least two automatic casts land.
        /// </summary>
        public static IEnumerable<object> WorldRecastContinues(CheckContext context)
        {
            if (!TryRequireLoop(context, out ModAccess mod)) yield break;
            var arm = new ArmedLoop();
            foreach (object step in ArmLoop(context, arm)) yield return step;
            if (!arm.Ok)
            {
                context.Fail(arm.Problem);
                yield break;
            }
            List<CastRecord> Landed() => CastMonitor.After(arm.Manual).Where(record => !record.Manual && record.LandingPixel != null).ToList();
            var wait = new WaitResult();
            foreach (object step in Wait.Until(() => Landed().Count >= 2, AutomaticCastTimeoutMs, wait)) yield return step;
            string state = $"first: {arm.Manual.Describe()} | automatic: [{string.Join("; ", CastMonitor.After(arm.Manual).Select(record => record.Describe()))}] | {DescribeLoop(mod)}";
            if (wait.Met) context.Pass(state);
            else context.Fail(Text.Join($"only {Landed().Count} automatic cast(s) landed within {AutomaticCastTimeoutMs}ms after the first one", state));
        }

        /// <summary>
        /// From an armed loop at the Beach, with stamina set so the next cast would exhaust the
        /// player (the game's cast cost), the loop stops, opens the game menu, shows the stamina
        /// notice and starts no further cast.
        /// </summary>
        public static IEnumerable<object> StaminaStopOpensGameMenu(CheckContext context)
        {
            if (!TryRequireLoop(context, out ModAccess mod)) yield break;
            var arm = new ArmedLoop();
            foreach (object step in ArmLoop(context, arm)) yield return step;
            if (!arm.Ok)
            {
                context.Fail(arm.Problem);
                yield break;
            }

            // Pulling a fish grants XP and can lower the next cast's cost by 0.1. Set
            // stamina after that award, while the pull animation still blocks recasting.
            var automatic = CastMonitor.After(arm.Manual).First(record => !record.Manual);
            var wait = new WaitResult();
            foreach (object step in Wait.Until(() => automatic.Caught, CatchTimeoutMs, wait)) yield return step;
            if (!wait.Met)
            {
                context.Fail($"no catch on the automatic cast: {automatic.Describe()} {DescribeLoop(mod)}");
                yield break;
            }

            if (!RequireLoopOnRod(context, mod, "lowering the stamina")) yield break;
            int level = Game1.player.FishingLevel;
            float cost = 8f - level * 0.1f;
            string notice = Notice(mod, StaminaNoticeKey);
            Hud.Remove(notice);
            Game1.player.Stamina = cost;
            int attempts = CastMonitor.All.Count;
            foreach (object step in WaitForStopMenu(context, wait)) yield return step;

            var problems = new List<string>();
            if (!wait.Met) problems.Add("the game menu did not open");
            AddStopProblems(mod, notice, CastMonitor.All.Skip(attempts).ToList(), problems);
            if (Game1.player.exhausted.Value || Game1.player.Stamina <= 0f) problems.Add($"the player was exhausted (stamina {Game1.player.Stamina:F1})");
            Report(context, problems, $"fishing level={level}->{Game1.player.FishingLevel} cast cost={cost:F1} stamina now={Game1.player.Stamina:F1} menu={Game1.activeClickableMenu?.GetType().Name ?? "none"} {DescribeLoop(mod)} hud={Hud.DescribeAll()}");
        }

        /// <summary>
        /// From an armed loop at the Beach, with the stop time set to the next 10-minute mark, no
        /// cast starts once the clock reaches it, the loop stops with the game menu open and the
        /// stop-time notice shows.
        /// </summary>
        public static IEnumerable<object> StopTimeStopsRecast(CheckContext context)
        {
            if (!TryRequireLoop(context, out ModAccess mod)) yield break;
            var arm = new ArmedLoop();
            foreach (object step in ArmLoop(context, arm)) yield return step;
            if (!arm.Ok)
            {
                context.Fail(arm.Problem);
                yield break;
            }

            int now = Game1.timeOfDay;
            int stopTime = now % 100 >= 50 ? now - now % 100 + 100 : now + 10;
            if (stopTime > LastStopTime)
            {
                context.Fail($"the clock ({now}) is past the last valid stop time {LastStopTime}");
                yield break;
            }
            string notice = Notice(mod, TimeNoticeKey);
            Hud.Remove(notice);
            if (!RequireLoopOnRod(context, mod, "setting the stop time")) yield break;
            mod.TrySetConfig("StopAutoRecastAtTime", stopTime, context.Cleanup, out _);

            var wait = new WaitResult();
            foreach (object step in Wait.Until(() => Game1.timeOfDay >= stopTime, ClockTimeoutMs, wait)) yield return step;
            if (!wait.Met)
            {
                context.Fail($"the clock did not reach {stopTime} within {ClockTimeoutMs}ms (now {Game1.timeOfDay})");
                yield break;
            }
            int reachedTick = Game1.ticks;
            foreach (object step in WaitForStopMenu(context, wait)) yield return step;

            var problems = new List<string>();
            if (!wait.Met) problems.Add("the game menu did not open");
            AddStopProblems(mod, notice, CastMonitor.All.Where(record => record.StartTick >= reachedTick).ToList(), problems);
            Report(context, problems, $"stop time={stopTime} reached at tick {reachedTick} menu={Game1.activeClickableMenu?.GetType().Name ?? "none"} {DescribeLoop(mod)} hud={Hud.DescribeAll()}");
        }

        /// <summary>
        /// The stop time is reached while an armed loop waits for a bite that never comes. The line
        /// is reeled in, the swapped bait goes back, and the game menu opens. A manual cast after
        /// that shows the notice, does not arm the loop and stays in the water.
        /// </summary>
        public static IEnumerable<object> StopTimeReelsInWaitingLine(CheckContext context)
        {
            if (!TryRequireLoop(context, out ModAccess mod)) yield break;
            if (!PrepareLoopCast(context, mod, out _)) yield break;
            if (!mod.TrySetConfig("AlwaysMagicBait", true, context.Cleanup, out string error))
            {
                context.Fail(error);
                yield break;
            }
            var rod = ItemRegistry.Create<FishingRod>("(T)IridiumRod");
            var bait = ItemRegistry.Create<StardewValley.Object>("(O)685", 5);
            rod.attachments[0] = bait;
            Game1.player.Items[Game1.player.CurrentToolIndex] = rod;

            var cast = new LandedCast();
            foreach (object step in CastAt(context, RecastChecks.GoToBeach, cast)) yield return step;
            for (int tick = 0; tick < 2; tick++) yield return null;
            if (!cast.Ok || !LoopArmed(mod) || !rod.isFishing || rod.GetBait()?.QualifiedItemId != MagicBaitId)
            {
                context.Fail($"positive control failed: no armed loop waiting with Magic Bait ({cast.Detail}) bait={rod.GetBait()?.QualifiedItemId} {DescribeLoop(mod)}");
                yield break;
            }

            string notice = Notice(mod, TimeNoticeKey);
            Hud.Remove(notice);
            int stopTime = Game1.timeOfDay, stopTick = Game1.ticks;
            mod.TrySetConfig("StopAutoRecastAtTime", stopTime, context.Cleanup, out _);
            var wait = new WaitResult();
            foreach (object step in WaitForStopMenu(context, wait)) yield return step;
            int menuTick = Game1.ticks;

            var problems = new List<string>();
            if (!wait.Met) problems.Add("the game menu did not open");
            AddStopProblems(mod, notice, CastMonitor.All.Where(record => record.StartTick >= stopTick).ToList(), problems);
            if (cast.Record.Caught) problems.Add("the empty line caught something");
            if (rod.GetBait() != bait || bait.Stack != 5) problems.Add($"the bait is now {rod.GetBait()?.QualifiedItemId}x{rod.GetBait()?.Stack}");
            string state = $"stop time={stopTime} menu after {menuTick - stopTick} ticks {DescribeLoop(mod)}";
            if (problems.Count > 0)
            {
                Report(context, problems, state);
                yield break;
            }

            Game1.exitActiveMenu();
            Hud.Remove(notice);
            var late = new LandedCast();
            foreach (object step in CastAt(context, RecastChecks.GoToBeach, late)) yield return step;
            for (int tick = 0; tick < 120; tick++) yield return null;
            if (!late.Ok) problems.Add($"the manual cast after the stop time did not land ({late.Detail})");
            else if (!rod.isFishing || Game1.activeClickableMenu != null) problems.Add("the manual cast after the stop time was ended");
            if (LoopArmed(mod)) problems.Add("the manual cast after the stop time armed the loop");
            if (!Hud.Has(notice)) problems.Add("the manual cast after the stop time showed no notice");
            Report(context, problems, $"{state} | later cast: {late.Record?.Describe()} isFishing={rod.isFishing} menu={Game1.activeClickableMenu?.GetType().Name ?? "none"}");
        }

        /// <summary>
        /// From an armed loop at the Beach, the player is moved east along the pier with simulated
        /// movement input; the loop stops with the no-water notice and starts no further cast.
        /// </summary>
        public static IEnumerable<object> MovementStopsRecast(CheckContext context)
        {
            if (!TryRequireLoop(context, out ModAccess mod)) yield break;
            var arm = new ArmedLoop();
            foreach (object step in ArmLoop(context, arm)) yield return step;
            if (!arm.Ok)
            {
                context.Fail(arm.Problem);
                yield break;
            }

            string notice = Notice(mod, NoWaterNoticeKey);
            Hud.Remove(notice);
            context.Cleanup.Add("halted the player", () =>
            {
                Game1.player.Halt();
                return null;
            });
            if (!RequireLoopOnRod(context, mod, "moving the player")) yield break;
            var simulator = new SmokeInputSimulator { HoldMoveRight = true };
            InputDriver.SetSimulator(simulator);
            Microsoft.Xna.Framework.Point before = Game1.player.StandingPixel;

            // Movement is possible only between casts, once a catch is put away.
            var wait = new WaitResult();
            foreach (object step in Wait.Until(() => Game1.player.StandingPixel != before, MoveTimeoutMs, wait)) yield return step;
            int movedTick = Game1.ticks;
            Microsoft.Xna.Framework.Point after = Game1.player.StandingPixel;
            simulator.HoldMoveRight = false;
            simulator.ReleaseMoveRight = true;
            yield return null;
            InputDriver.SetSimulator(null);
            Game1.player.Halt();
            if (!wait.Met)
            {
                context.Fail($"the player did not move within {MoveTimeoutMs}ms: {DescribeLoop(mod)}");
                yield break;
            }

            foreach (object step in Wait.Until(() => !LoopArmed(mod), ClearTimeoutMs, wait)) yield return step;
            var problems = new List<string>();
            AddStopProblems(mod, notice, CastMonitor.All.Where(record => record.StartTick >= movedTick).ToList(), problems);
            Report(context, problems, $"moved from ({before.X},{before.Y}) to ({after.X},{after.Y}) at tick {movedTick}, facing {Game1.player.FacingDirection} {DescribeLoop(mod)} hud={Hud.DescribeAll()}");
        }

        /// <summary>
        /// A movement key pressed while the first manual cast is still in the air cancels the armed
        /// loop with the manual-stop notice.
        /// </summary>
        public static IEnumerable<object> FirstFlightMovementCancelsLoop(CheckContext context)
        {
            if (!TryRequireLoop(context, out ModAccess mod)) yield break;
            if (!PrepareLoopCast(context, mod, out SButton move)) yield break;
            string notice = Notice(mod, ManualNoticeKey);
            Hud.Remove(notice);

            var spot = new StepResult();
            foreach (object step in RecastChecks.GoToBeach(spot)) yield return step;
            if (!spot.Ok)
            {
                context.Fail($"the Beach spot is not ready: {spot.Describe()}");
                yield break;
            }

            bool pressed = false;
            bool armedAtPress = false;
            string pressError = null;
            var cast = new CastObservation();
            foreach (object step in ManualCasting.Cast(context.Helper, context.Input, CastRoute.GameInput, ShortCastPower, cast))
            {
                if (!pressed && pressError == null && Spots.CurrentRod is { castedButBobberStillInAir: true })
                {
                    armedAtPress = LoopArmed(mod);
                    if (ModButtonPress.TryRaise(context.Helper, move, out pressError)) pressed = true;
                }
                yield return step;
            }
            for (int tick = 0; tick < 2; tick++) yield return null;

            var problems = new List<string>();
            if (pressError != null) problems.Add(pressError);
            else if (!pressed) problems.Add("the cast was never seen in the air, so no key was pressed");
            else if (!armedAtPress) problems.Add("positive control failed: the loop was not armed when the key was pressed");
            if (!cast.Landed) problems.Add($"the cast did not land: {cast.Describe()}");
            if (!cast.MinimizedThroughout) problems.Add("window restored during the cast");
            if (LoopArmed(mod)) problems.Add("the loop is still armed after landing");
            if (!Hud.Has(notice)) problems.Add($"the manual-stop notice \"{notice}\" is not shown");
            Report(context, problems, $"key={move} pressedInFlight={pressed} armedAtPress={armedAtPress} cast: {cast.Describe()} {DescribeLoop(mod)}");
        }

        /// <summary>
        /// A movement key pressed after the cast has landed cancels the armed loop with the
        /// manual-stop notice, and so does the left stick of a controller on the next cast.
        /// </summary>
        public static IEnumerable<object> LandedMovementCancelsLoop(CheckContext context)
        {
            if (!TryRequireLoop(context, out ModAccess mod)) yield break;
            if (!PrepareLoopCast(context, mod, out SButton move)) yield break;
            string notice = Notice(mod, ManualNoticeKey);
            var problems = new List<string>();
            foreach (SButton button in new[] { move, SButton.LeftThumbstickRight })
            {
                var cast = new LandedCast();
                foreach (object step in CastAt(context, RecastChecks.GoToBeach, cast)) yield return step;
                for (int tick = 0; tick < 2; tick++) yield return null;
                if (!cast.Ok || !LoopArmed(mod))
                {
                    context.Fail($"positive control failed: no landed cast with an armed loop before {button} ({cast.Detail}) {DescribeLoop(mod)}");
                    yield break;
                }

                Hud.Remove(notice);
                if (!RequireLoopOnRod(context, mod, $"pressing {button}")) yield break;
                if (!ModButtonPress.TryRaise(context.Helper, button, out string pressError))
                {
                    context.Fail(pressError);
                    yield break;
                }
                var wait = new WaitResult();
                foreach (object step in Wait.Until(() => !LoopArmed(mod), ClearTimeoutMs, wait)) yield return step;
                if (!wait.Met) problems.Add($"pressing {button} after the landing did not cancel the loop");
                if (!Hud.Has(notice)) problems.Add($"the manual-stop notice \"{notice}\" is not shown after {button}");
            }
            Report(context, problems, $"keys={move},{SButton.LeftThumbstickRight} {DescribeLoop(mod)} hud={Hud.DescribeAll()}");
        }

        /// <summary>
        /// With automatic recasting on, a first manual cast from the Beach pier spot facing up lands
        /// on the pier, not in water. The loop must not stop silently: within the observation
        /// window it either shows one of its stop notices or stays armed and attempts a cast.
        /// </summary>
        public static IEnumerable<object> FirstCastOffWaterDoesNotStopSilently(CheckContext context)
        {
            if (!TryRequireLoop(context, out ModAccess mod)) yield break;
            if (!Prepare(context, mod, new (string, object)[] { ("AutoRecast", true), ("BiteFaster", false), ("HitAutomatically", false) })) yield break;
            HoldBiteOff(context.Cleanup);
            string[] notices = new[] { StaminaNoticeKey, TimeNoticeKey, NoWaterNoticeKey, ManualNoticeKey }.Select(key => Notice(mod, key)).ToArray();
            foreach (string notice in notices) Hud.Remove(notice);

            var spot = new StepResult();
            foreach (object step in RecastChecks.GoToBeach(spot)) yield return step;
            if (!spot.Ok)
            {
                context.Fail($"the Beach spot is not ready: {spot.Describe()}");
                yield break;
            }
            Game1.player.faceDirection(Spots.FacingUp);
            Game1.player.Halt();

            // The cast flies the minimum distance, two tiles; in flight the game may shift it one
            // tile sideways onto water. None of those tiles may be fishable.
            Microsoft.Xna.Framework.Point standing = Game1.player.StandingPixel;
            int landX = standing.X / 64, landY = (standing.Y - MinimumCastDistancePx) / 64;
            List<string> wet = Enumerable.Range(landX - 1, 3).Where(x => Game1.currentLocation.isTileFishable(x, landY)).Select(x => $"({x},{landY})").ToList();
            if (wet.Count > 0)
            {
                context.Fail($"the spot does not face dry tiles: {string.Join(", ", wet)} fishable");
                yield break;
            }

            HashSet<HUDMessage> before = Hud.Snapshot();
            int first = CastMonitor.All.Count;
            bool armedInCast = false;
            var cast = new CastObservation();
            foreach (object step in ManualCasting.Cast(context.Helper, context.Input, CastRoute.GameInput, OffWaterCastPower, cast))
            {
                armedInCast |= LoopArmed(mod);
                yield return step;
            }
            armedInCast |= LoopArmed(mod);
            CastRecord manual = CastMonitor.All.Skip(first).FirstOrDefault(record => record.Manual);
            if (manual == null || !armedInCast)
            {
                context.Fail($"positive control failed: {(manual == null ? "no manual cast was recorded" : "the manual cast did not arm the loop")} ({cast.Describe()})");
                yield break;
            }
            if (!cast.MinimizedThroughout || !cast.LandedOffWater)
            {
                context.Fail($"expected a minimized cast that landed off water: {cast.Describe()}");
                yield break;
            }

            List<HUDMessage> ModNotices() => Game1.hudMessages.Where(message => !before.Contains(message) && notices.Contains(message.message)).ToList();
            List<CastRecord> Automatic() => CastMonitor.After(manual).Where(record => !record.Manual).ToList();
            var wait = new WaitResult();
            foreach (object step in Wait.Until(() => ModNotices().Count > 0 || (LoopArmed(mod) && Automatic().Count > 0), ObserveOffWaterMs, wait)) yield return step;

            List<HUDMessage> shown = ModNotices();
            List<CastRecord> automatic = Automatic();
            bool armed = LoopArmed(mod);
            string outcome = shown.Count > 0 ? "the mod showed a notice" : armed && automatic.Count > 0 ? "the loop stayed armed and made an automatic cast" : armed ? "the loop stayed armed but made no cast" : "the loop was disarmed without any notice";
            string state = $"outcome: {outcome} | armedDuringCast={armedInCast} armedNow={armed} notices={Hud.Describe(shown)} automatic=[{string.Join("; ", automatic.Select(record => record.Describe()))}] | " +
                $"manual: {manual.Describe()} attempts={CastMonitor.All.Count - first} free={Context.IsPlayerFree} usingTool={Game1.player.UsingTool} inUse={manual.Rod.inUse()} bobberTile=({cast.BobberTile.X},{cast.BobberTile.Y}) castOutcome={cast.Outcome} | observed {wait.ElapsedMs}ms | new hud={Hud.Describe(Game1.hudMessages.Where(message => !before.Contains(message)))}";
            if (wait.Met) context.Pass(state);
            else context.Fail(Text.Join($"within {ObserveOffWaterMs}ms after the off-water first cast {outcome}", state));
        }

        /// <summary>
        /// With treasure guaranteed through the mod's option, the treasure found with a catch is
        /// moved into the inventory and its menu closes without input.
        /// </summary>
        public static IEnumerable<object> TreasureAutoCollected(CheckContext context)
        {
            ModAccess mod = context.Mod(out string modError);
            if (mod == null || CastMonitor.InstallError != null)
            {
                context.Fail(modError ?? CastMonitor.InstallError);
                yield break;
            }
            if (!Prepare(context, mod, new (string, object)[]
            {
                ("AutoRecast", false), ("BiteFaster", true), ("HitAutomatically", true), ("SkipMinigame", true),
                ("TreasureAlwaysBeFound", true), ("AutoCollectFishingTreasure", true)
            })) yield break;

            var held = new HeldCatch();
            foreach (object step in HoldTreasureCatch(context, held)) yield return step;
            if (held.Problem != null)
            {
                context.Fail(held.Problem);
                yield break;
            }

            FishingRod rod = held.Rod;
            var wait = new WaitResult();
            int fish = rod.numberOfFishCaught;
            int before = Spots.InventoryItemCount();
            // The click that puts the held fish away and opens the treasure.
            rod.doneHoldingFish(Game1.player);
            foreach (object step in Wait.Until(() => Spots.InventoryItemCount() >= before + fish + 1 && Game1.activeClickableMenu == null && !rod.showingTreasure, PutAwayTimeoutMs, wait)) yield return step;
            int after = Spots.InventoryItemCount();
            string state = $"items before={before} after={after} fish={fish} menu={Game1.activeClickableMenu?.GetType().Name ?? "none"} showingTreasure={rod.showingTreasure} {CastMonitor.LastPull?.Describe()}";
            if (wait.Met) context.Pass(state);
            else context.Fail(Text.Join(Game1.activeClickableMenu is ItemGrabMenu ? "the treasure menu stayed open" : "the treasure items did not reach the inventory", state));
        }

        /// <summary>
        /// Two or three fish caught together with treasure while the inventory has no room, or room
        /// for only one of them. Every fish must end up in the inventory or in the treasure menu, even
        /// when the mod is turned off while the chest opens.
        /// </summary>
        public static IEnumerable<object> FullInventoryKeepsEveryFish(CheckContext context)
        {
            ModAccess mod = context.Mod(out string error);
            if (mod == null || CastMonitor.PullInstallError != null)
            {
                context.Fail(error ?? CastMonitor.PullInstallError);
                yield break;
            }
            if (!Prepare(context, mod, new (string, object)[]
            {
                ("AutoRecast", false), ("BiteFaster", true), ("HitAutomatically", true), ("SkipMinigame", true),
                ("TreasureAlwaysBeFound", true), ("AlwaysCaughtDoubleFish", true), ("CaughtDoubleFishOnAnyBait", true),
                ("AlwaysMagicBait", false), ("AlwaysCuriosityLure", false), ("AutoCollectFishingTreasure", false)
            })) yield break;

            var notes = new List<string>();
            foreach ((string baitId, int expected, int room, bool collect, bool disable) in new[] { ("(O)685", 2, 0, false, false), ("(O)685", 2, 0, false, true), ("(O)ChallengeBait", 3, 1, false, false), ("(O)ChallengeBait", 3, 0, true, false) })
            {
                mod.TrySetConfig("AutoCollectFishingTreasure", collect, context.Cleanup, out _);
                var rod = ItemRegistry.Create<FishingRod>("(T)IridiumRod");
                rod.attachments[0] = ItemRegistry.Create<StardewValley.Object>(baitId, MaxCatchAttempts + 1);
                Game1.player.Items[Game1.player.CurrentToolIndex] = rod;
                var held = new HeldCatch();
                foreach (object step in HoldTreasureCatch(context, held)) yield return step;
                if (held.Problem != null || held.Rod != rod || rod.numberOfFishCaught != expected)
                {
                    context.Fail($"positive control failed with {baitId}: {held.Problem ?? $"{rod.numberOfFishCaught} fish held"}");
                    yield break;
                }

                // Leave no free slot, and no stack the fish could join beyond the given room.
                string fishId = rod.whichFish.QualifiedItemId;
                IList<Item> items = Game1.player.Items;
                for (int i = 0; i < items.Count; i++)
                {
                    if (items[i] == null || items[i].QualifiedItemId == fishId) items[i] = ItemRegistry.Create("(W)0");
                }
                if (room > 0)
                {
                    int slot = Enumerable.Range(0, items.Count).First(i => items[i].QualifiedItemId == "(W)0");
                    items[slot] = ItemRegistry.Create(fishId, 999 - room, rod.fishQuality);
                }
                int Fish(IEnumerable<Item> list) => list.Where(item => item?.QualifiedItemId == fishId).Sum(item => item.Stack);
                int before = Fish(items);
                rod.doneHoldingFish(Game1.player);
                if (disable)
                {
                    for (int tick = 0; tick < 5; tick++) yield return null;
                    mod.TrySetConfig("Enabled", false, context.Cleanup, out _);
                }
                var wait = new WaitResult();
                foreach (object step in Wait.Until(() => Game1.activeClickableMenu is ItemGrabMenu { context: FishingRod }, PutAwayTimeoutMs, wait)) yield return step;
                for (int tick = 0; tick < 5; tick++) yield return null;
                var menu = Game1.activeClickableMenu as ItemGrabMenu;
                int packed = Fish(items) - before;
                int left = menu == null ? 0 : Fish(menu.ItemsToGrabMenu.actualInventory);
                notes.Add($"{baitId} fish={fishId} room={room} collect={collect} disable={disable} packed={packed} menu={left}");
                mod.TrySetConfig("Enabled", true, context.Cleanup, out _);
                Game1.exitActiveMenu();
                for (int i = 0; i < items.Count; i++)
                {
                    if (items[i]?.QualifiedItemId == "(W)0" || items[i]?.QualifiedItemId == fishId) items[i] = null;
                }
                if (menu == null || packed != room || left != expected - room)
                {
                    context.Fail(Text.Join($"expected {room} fish in the inventory and {expected - room} in the menu", string.Join("; ", notes)));
                    yield break;
                }
            }
            context.Pass(string.Join("; ", notes));
        }

        /// <summary>Disabling during a forced charge must leave the same rod usable at partial power.</summary>
        public static IEnumerable<object> ToggleDuringCharge(CheckContext context)
        {
            if (!TryRequireLoop(context, out ModAccess mod)) yield break;
            if (!mod.TryGetField(KeysField, out object keys, out string error) || keys?.GetType().GetProperty(ToggleKeyProperty)?.GetValue(keys) is not SButton toggle)
            {
                context.Fail(error ?? "missing toggle key");
                yield break;
            }
            if (!Prepare(context, mod, new (string, object)[] { ("AlwaysMaxCastPower", true), ("AutoRecast", false) })) yield break;
            HoldBiteOff(context.Cleanup);
            var spot = new StepResult();
            foreach (object step in RecastChecks.GoToBeach(spot)) yield return step;
            if (!spot.Ok)
            {
                context.Fail(spot.Describe());
                yield break;
            }

            var rod = Spots.CurrentRod;
            var first = new CastObservation();
            bool toggled = false;
            foreach (object step in ManualCasting.Cast(context.Helper, context.Input, CastRoute.GameInput, 1f, first))
            {
                if (!toggled && rod.isTimingCast && rod.castingPower == 1f)
                    toggled = ModButtonPress.TryRaise(context.Helper, toggle, out error);
                yield return step;
            }
            if (!toggled || !first.Landed || !first.MinimizedThroughout || !mod.TryGetConfig("Enabled", out object enabled, out error) || enabled is not false)
            {
                context.Fail($"could not disable mid-charge: {error} {first.Describe()}");
                yield break;
            }
            var second = new LandedCast();
            foreach (object step in CastAt(context, RecastChecks.GoToBeach, second, 0.5f)) yield return step;
            string state = $"charge speed={rod.castingTimerSpeed} second cast={second.Record?.Describe()} {second.Detail}";
            if (!second.Ok || second.Record?.Rod != rod || second.Record.ReleasePower is not (>= 0.45f and <= 0.55f))
                context.Fail(state);
            else context.Pass(state);
        }

        /// <summary>
        /// The mod's toggle key, pressed with an armed loop, turns the mod off and disarms the loop.
        /// A second press turns it on again.
        /// </summary>
        public static IEnumerable<object> ToggleHotkeyDisablesMod(CheckContext context)
        {
            if (!TryRequireLoop(context, out ModAccess mod)) yield break;
            if (!mod.TryGetField(KeysField, out object keys, out string keysError) || keys?.GetType().GetProperty(ToggleKeyProperty)?.GetValue(keys) is not SButton toggle)
            {
                context.Fail(keysError ?? $"missing member {keys?.GetType().FullName ?? "keys"}.{ToggleKeyProperty}");
                yield break;
            }
            if (!Prepare(context, mod, new (string, object)[] { ("AutoRecast", true), ("AlwaysMaxCastPower", false), ("CastAtFishingBubbles", false), ("StopAutoRecastAtTime", 0), ("BiteFaster", false), ("HitAutomatically", false), ("SkipMinigame", false) })) yield break;
            HoldBiteOff(context.Cleanup);

            var cast = new LandedCast();
            foreach (object step in CastAt(context, RecastChecks.GoToBeach, cast)) yield return step;
            var wait = new WaitResult();
            if (cast.Ok)
            {
                foreach (object step in Wait.Until(() => LoopArmed(mod), CatchTimeoutMs, wait)) yield return step;
            }
            if (!cast.Ok || !wait.Met)
            {
                context.Fail($"positive control failed: no armed loop ({cast.Detail}) {DescribeLoop(mod)}");
                yield break;
            }

            var problems = new List<string>();
            if (!ModButtonPress.TryRaise(context.Helper, toggle, out string pressError))
            {
                context.Fail(pressError);
                yield break;
            }
            for (int tick = 0; tick < 2; tick++) yield return null;
            mod.TryGetConfig("Enabled", out object enabled, out _);
            string state = $"after {toggle}: Enabled={enabled} {DescribeLoop(mod)}";
            if (enabled is not false) problems.Add($"Enabled is {enabled} after the toggle key");
            if (LoopArmed(mod)) problems.Add("the loop is still armed");

            if (!ModButtonPress.TryRaise(context.Helper, toggle, out pressError))
            {
                problems.Add(pressError);
            }
            yield return null;
            mod.TryGetConfig("Enabled", out enabled, out _);
            if (enabled is not true) problems.Add($"a second press left Enabled={enabled}");
            Report(context, problems, state);
        }

        /// <summary>
        /// Plays the game's minigame to a win the way a player does, by keeping the bar on the fish;
        /// optionally forces the perfect flag. Called on every update while the minigame is open.
        /// </summary>
        private static void WinMinigame(BobberBar bar, bool? perfect)
        {
            if (perfect is { } value) bar.perfect = value;
            bar.bobberPosition = bar.bobberBarPos + bar.bobberBarHeight / 2f - 25f;
            bar.distanceFromCatching = 1f;
        }

        /// <summary>
        /// Makes one short cast at the Beach and waits until the catch is held up, records it,
        /// then puts the catch away as a click does and waits until the player is free again.
        /// </summary>
        private static IEnumerable<object> CatchOnce(CheckContext context, CatchObservation observation, System.Action<BobberBar> driveBar = null)
        {
            var cast = new LandedCast();
            foreach (object step in CastAt(context, RecastChecks.GoToBeach, cast)) yield return step;
            if (!cast.Ok)
            {
                observation.Detail = cast.Detail;
                yield break;
            }
            var wait = new WaitResult();
            foreach (object step in Wait.Until(() =>
            {
                if (driveBar != null && Game1.activeClickableMenu is BobberBar bar) driveBar(bar);
                return cast.Record.Caught && Spots.CurrentRod is { fishCaught: true };
            }, CatchTimeoutMs, wait)) yield return step;
            FishingRod rod = Spots.CurrentRod;
            if (!wait.Met || rod == null)
            {
                observation.Detail = $"the catch did not complete: {cast.Record.Describe()}";
                yield break;
            }
            observation.FishId = rod.whichFish?.QualifiedItemId;
            observation.Quality = rod.fishQuality;
            observation.Count = rod.numberOfFishCaught;
            observation.Junk = rod.lastCatchWasJunk;
            observation.Pull = CastMonitor.LastPull is { } pull && pull.Tick >= cast.Record.StartTick ? pull : null;

            rod.doneHoldingFish(Game1.player);
            foreach (object step in Wait.Until(() => !rod.inUse() && !rod.fishCaught && Game1.activeClickableMenu == null && Context.IsPlayerFree, PutAwayTimeoutMs, wait)) yield return step;
            if (!wait.Met)
            {
                observation.Detail = $"the catch was not put away (menu={Game1.activeClickableMenu?.GetType().Name ?? "none"} inUse={rod.inUse()} fishCaught={rod.fishCaught})";
                yield break;
            }
            observation.Ok = true;
        }

        /// <summary>
        /// Casts until a minigame catch with treasure is held up. A junk catch skips the minigame,
        /// where the treasure is decided, so it is put away and the cast repeated.
        /// </summary>
        private static IEnumerable<object> HoldTreasureCatch(CheckContext context, HeldCatch result)
        {
            var wait = new WaitResult();
            var cast = new LandedCast();
            FishingRod rod = null;
            var junk = new List<string>();
            for (int attempt = 1; attempt <= MaxCatchAttempts; attempt++)
            {
                cast = new LandedCast();
                foreach (object step in CastAt(context, RecastChecks.GoToBeach, cast)) yield return step;
                if (!cast.Ok) break;
                foreach (object step in Wait.Until(() => cast.Record.Caught && Spots.CurrentRod is { fishCaught: true }, CatchTimeoutMs, wait)) yield return step;
                rod = Spots.CurrentRod;
                if (!wait.Met || rod == null || !rod.lastCatchWasJunk) break;
                junk.Add(rod.whichFish?.QualifiedItemId);
                rod.doneHoldingFish(Game1.player);
                foreach (object step in Wait.Until(() => !rod.inUse() && !rod.fishCaught && Game1.activeClickableMenu == null && Context.IsPlayerFree, PutAwayTimeoutMs, wait)) yield return step;
            }
            if (!cast.Ok || !wait.Met || rod == null || rod.lastCatchWasJunk)
                result.Problem = $"positive control failed: no minigame catch to hold ({cast.Detail}) {cast.Record?.Describe()} junk catches=[{string.Join(",", junk)}]";
            else if (!rod.treasureCaught)
                result.Problem = $"the treasure fixture did not apply: the catch has no treasure ({CastMonitor.LastPull?.Describe() ?? "no pull recorded"})";
            else
                result.Rod = rod;
        }

        private static bool TryRequireLoop(CheckContext context, out ModAccess mod)
        {
            mod = context.Mod(out string error);
            if (mod == null || !mod.TryGetAutoRecastRod(out _, out error) || CastMonitor.InstallError != null)
            {
                context.Fail(error ?? CastMonitor.InstallError);
                return false;
            }
            if (mod.Translation == null)
            {
                context.Fail($"the translations of {mod.TypeName} cannot be read");
                return false;
            }
            return true;
        }

        /// <summary>Sets the given options on top of a plain cast, fills the stamina and selects a rod; all undone afterwards.</summary>
        private static bool Prepare(CheckContext context, ModAccess mod, (string Name, object Value)[] options)
        {
            // Registered first, so they run last: the inventory is put back once fishing has stopped.
            Spots.KeepInventory(context.Cleanup);
            context.Cleanup.Add("stopped fishing", Scenarios.StopFishing);
            Spots.CloseMenuAfterwards(context.Cleanup);
            foreach ((string name, object value) in new (string, object)[] { ("Enabled", true), ("AlwaysMaxCastPower", false), ("CastAtFishingBubbles", false), ("StopAutoRecastAtTime", 0) }.Concat(options))
            {
                if (!mod.TrySetConfig(name, value, context.Cleanup, out string error))
                {
                    context.Fail(error);
                    return false;
                }
            }
            Spots.FillStamina(context.Cleanup);
            if (!Scenarios.TryEquipRod(out string rodDetail))
            {
                context.Fail($"no fishing rod could be selected: {rodDetail}");
                return false;
            }
            return true;
        }

        /// <summary>Options for a loop that arms on the first cast but waits without a bite, and the movement key to press.</summary>
        private static bool PrepareLoopCast(CheckContext context, ModAccess mod, out SButton move)
        {
            if (!ModButtonPress.TryGetKeyboardButton(Game1.options?.moveRightButton, "move right", out move, out string keyError))
            {
                context.Fail(keyError);
                return false;
            }
            if (!Prepare(context, mod, new (string, object)[] { ("AutoRecast", true), ("BiteFaster", false), ("HitAutomatically", false) })) return false;
            HoldBiteOff(context.Cleanup);
            return true;
        }

        private static void HoldBiteOff(CleanupList cleanup)
        {
            CastMonitor.HoldBiteOff = true;
            cleanup.Add("let the bite come again", () =>
            {
                CastMonitor.HoldBiteOff = false;
                return null;
            });
        }

        /// <summary>Stops any fishing, goes to the spot and makes one short manual cast that must land.</summary>
        private static IEnumerable<object> CastAt(CheckContext context, Func<StepResult, IEnumerable<object>> goTo, LandedCast result, float power = ShortCastPower)
        {
            Scenarios.StopFishing();
            var spot = new StepResult();
            foreach (object step in goTo(spot)) yield return step;
            if (!spot.Ok)
            {
                result.Detail = $"the spot is not ready: {spot.Describe()}";
                yield break;
            }

            int before = CastMonitor.All.Count;
            var cast = new CastObservation();
            foreach (object step in ManualCasting.Cast(context.Helper, context.Input, CastRoute.GameInput, power, cast)) yield return step;
            result.Record = CastMonitor.All.Skip(before).FirstOrDefault(record => record.Manual);
            if (!cast.Landed) result.Detail = $"the cast did not land: {cast.Describe()}";
            else if (!cast.MinimizedThroughout) result.Detail = $"the game window was restored during the cast: {cast.Describe()}";
            else if (result.Record?.LandingPixel == null) result.Detail = $"the cast monitor recorded no landing: {cast.Describe()}";
            else result.Ok = true;
        }

        /// <summary>
        /// Arms the loop at the Beach: fills the stamina, makes the first manual cast and catch with
        /// the recast options, and waits for the first automatic cast.
        /// </summary>
        private static IEnumerable<object> ArmLoop(CheckContext context, ArmedLoop arm)
        {
            Spots.KeepInventory(context.Cleanup);
            context.Cleanup.Add("stopped fishing", Scenarios.StopFishing);
            Spots.CloseMenuAfterwards(context.Cleanup);
            Spots.FillStamina(context.Cleanup);
            var scenario = new RecastScenario("armed loop");
            var first = new StepResult();
            foreach (object step in RecastChecks.FirstCastAndCatch(context, scenario, CastRoute.GameInput, ShortCastPower, RecastChecks.GoToBeach, first)) yield return step;
            if (!first.Ok)
            {
                arm.Problem = $"positive control failed: {first.Describe()}";
                yield break;
            }
            var wait = new WaitResult();
            foreach (object step in Wait.Until(() => CastMonitor.After(scenario.ManualCast).Any(record => !record.Manual), AutomaticCastTimeoutMs, wait)) yield return step;
            if (!wait.Met)
            {
                arm.Problem = $"positive control failed: no automatic cast followed the first catch within {AutomaticCastTimeoutMs}ms";
                yield break;
            }
            arm.Manual = scenario.ManualCast;
            arm.Ok = true;
        }

        /// <summary>Waits for the game menu a stop opens, and registers closing it.</summary>
        private static IEnumerable<object> WaitForStopMenu(CheckContext context, WaitResult wait)
        {
            context.Cleanup.Add("closed the game menu", () =>
            {
                if (Game1.activeClickableMenu is GameMenu) Game1.exitActiveMenu();
                return null;
            });
            foreach (object step in Wait.Until(() => Game1.activeClickableMenu is GameMenu, StopTimeoutMs, wait)) yield return step;
        }

        private static void AddStopProblems(ModAccess mod, string notice, List<CastRecord> late, List<string> problems)
        {
            if (LoopArmed(mod)) problems.Add("the loop is still armed");
            if (late.Count > 0) problems.Add($"{late.Count} cast attempt(s) started after the stop condition: [{string.Join("; ", late.Select(record => record.Describe()))}]");
            if (!Hud.Has(notice)) problems.Add($"the notice \"{notice}\" is not shown");
        }

        private static void Report(CheckContext context, List<string> problems, string state)
        {
            if (problems.Count == 0) context.Pass(state);
            else context.Fail(Text.Join(string.Join("; ", problems), state));
        }

        /// <summary>FAILs unless the loop's rod reference is the rod in the player's hands right now.</summary>
        private static bool RequireLoopOnRod(CheckContext context, ModAccess mod, string stimulus)
        {
            mod.TryGetAutoRecastRod(out object rod, out _);
            if (rod != null && ReferenceEquals(rod, Spots.CurrentRod)) return true;
            context.Fail($"the loop was not armed on the current rod right before {stimulus} ({AutoRecastRodField}={(rod == null ? "null" : "another rod")}, castAttempts={CastMonitor.All.Count})");
            return false;
        }

        private static bool LoopArmed(ModAccess mod)
        {
            return mod.TryGetAutoRecastRod(out object rod, out _) && rod != null;
        }

        private static string DescribeLoop(ModAccess mod)
        {
            return $"{AutoRecastRodField}={(LoopArmed(mod) ? "set" : "null")} castAttempts={CastMonitor.All.Count}";
        }

        private static string Notice(ModAccess mod, string key) => mod.Translation.Get(key).ToString();
    }
}
