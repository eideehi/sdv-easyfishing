using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using StardewModdingAPI;
using StardewValley;
using StardewValley.Menus;
using StardewValley.Minigames;
using StardewValley.Tools;
using xTile.Dimensions;
using xTile.Layers;

namespace EideeEasyFishing.SmokeTest
{
    /// <summary>The outcome of one scenario setup step, with the notes it collected.</summary>
    internal sealed class StepResult
    {
        public bool Ok { get; set; }
        public List<string> Notes { get; } = new();

        public string Describe() => string.Join("; ", Notes);
    }

    /// <summary>
    /// A fishing scenario shared by the checks of one session: the first manual cast, whether it
    /// landed and caught a fish, and whether the contest is still running when there is one.
    /// </summary>
    internal sealed class RecastScenario
    {
        public RecastScenario(string name)
        {
            Name = name;
        }

        public string Name { get; }

        /// <summary>The first manual cast, as the cast monitor recorded it.</summary>
        public CastRecord ManualCast { get; set; }

        /// <summary>Whether the scenario's first cast and catch check ran in this launch.</summary>
        public bool Attempted { get; set; }

        /// <summary>Whether the first manual cast landed and its first catch completed.</summary>
        public bool FirstCatchCompleted { get; set; }

        /// <summary>Why the scenario did not reach its first catch, for the checks that depend on it.</summary>
        public string Problem { get; set; } = "the first cast and catch check did not run";

        /// <summary>Whether the contest is still running and can be shown in a screenshot.</summary>
        public Func<bool> Running { get; set; }
    }

    /// <summary>
    /// Scenario setup shared by checks and usable for manual review: entering the festival
    /// contests the way a player does, the fishing spots, the rod, and the mod options that
    /// drive a catch without input.
    /// </summary>
    internal static class Scenarios
    {
        public const string FairFestivalId = "fall16";
        public const string IceFestivalId = "winter8";
        public const string IceFishingSequenceId = "iceFishing";

        // The Fair's fishing booth: its Buildings tile indexes on this tile sheet open the booth
        // question, and the "Play" answer pays 50g and starts the minigame.
        private const string FairBoothTileSheet = "untitled tile sheet";
        private static readonly int[] FairBoothTileIndexes = { 503, 504 };
        private const string FairBoothQuestionKey = "fishingGame";
        private const string FairBoothPlayResponse = "Play";
        private const int FairBoothPrice = 50;
        private const int FairMoneyGiven = 500;
        private const string FairGameEndTimerField = "gameEndTimer";
        private const string FairStartTimerField = "timerToStart";

        // The festival host answer that starts a festival's main event.
        private const string FestivalHostName = "Lewis";
        private const string FestivalHostYesAnswer = "yes";

        // The game places the player here facing up when the ice contest starts. Nothing in
        // reach of that line is fishable, so a player walks to a hole: from this tile a cast
        // facing up lands two tiles ahead, on an ice hole.
        public static readonly Point IceContestStartTile = new(71, 35);
        public static readonly Point IceHoleFacingTile = new(70, 33);
        public static readonly Point IceHoleTile = new(70, 31);
        private const int FacingUp = 0;

        // The Beach's east pier: standing here facing down, a cast up to full power lands on
        // fishable open water.
        public const string BeachLocation = "Beach";
        public static readonly Point BeachSpotTile = new(83, 40);
        public static readonly Point BeachNearTargetTile = new(83, 42);
        private const int FacingDown = 2;

        private const string RodItemId = "(T)BambooPole";

        // Generous bounds for the condition waits; each wait ends as soon as its condition holds.
        private const int FestivalStartTimeoutMs = 30000;
        private const int SetUpTimeoutMs = 30000;
        private const int DialogueTimeoutMs = 15000;
        private const int MinigameStartTimeoutMs = 15000;
        private const int MinigameReadyTimeoutMs = 15000;
        private const int MainEventTimeoutMs = 60000;
        private const int ContestReadyTimeoutMs = 15000;
        private const int WarpTimeoutMs = 20000;
        private const int MinigameEndTimeoutMs = 15000;
        private const int MinigameCloseTimeoutMs = 30000;
        private const int MenuClearTimeoutMs = 10000;
        private const int FestivalExitTimeoutMs = 30000;

        /// <summary>
        /// Claims the launch's next festival. A festival this launch entered earlier is handed
        /// over (left through the game's own festival exit) before the next one is entered; any
        /// other active event cannot be handed over, so the festival scenario is skipped.
        /// </summary>
        public static bool TryClaimFestival(RunFacts facts, out bool handOver, out string skipReason)
        {
            handOver = false;
            skipReason = null;
            Event active = Game1.CurrentEvent;
            if (active == null && !Game1.eventUp)
            {
                facts.FestivalEntered = true;
                return true;
            }
            if (facts.FestivalEntered && active is { isFestival: true })
            {
                handOver = true;
                return true;
            }
            skipReason = $"an event this launch did not start is active (event={active?.id ?? "none"} eventUp={Game1.eventUp}); it cannot be handed over";
            return false;
        }

        /// <summary>
        /// Leaves the active festival the way a player does, so the next festival can be entered
        /// in the same launch. An open Fair fishing minigame is ended first through its own Escape
        /// handling (which ends the round, or cancels a stuck cast once the time is up) and its
        /// results run out until the minigame closes itself. Then the festival's leave question is
        /// opened and confirmed, which runs the game's festival exit: a fade, the warp to the farm
        /// and the clock set to the evening. Nothing in that path starts a new day; saves stay
        /// blocked and a day ending would abort the run.
        /// </summary>
        public static IEnumerable<object> LeaveFestival(StepResult result)
        {
            var wait = new WaitResult();
            Event festival = Game1.CurrentEvent;
            if (festival == null)
            {
                result.Ok = true;
                yield break;
            }
            string festivalId = festival.id;

            if (Game1.currentMinigame is FishingGame game)
            {
                foreach (object step in Wait.Until(() =>
                {
                    if (!game.gameDone) game.receiveKeyPress(Keys.Escape);
                    return game.gameDone;
                }, MinigameEndTimeoutMs, wait)) yield return step;
                result.Notes.Add(wait.Describe("the Fair minigame round to end after Escape", MinigameEndTimeoutMs));
                if (!wait.Met)
                {
                    result.Notes.Add($"minigame still running: {DescribeFishingState()}");
                    yield break;
                }

                foreach (object step in Wait.Until(() => Game1.currentMinigame == null && !Game1.globalFade, MinigameCloseTimeoutMs, wait)) yield return step;
                result.Notes.Add(wait.Describe("the Fair minigame results to finish and the minigame to close", MinigameCloseTimeoutMs));
                if (!wait.Met)
                {
                    result.Notes.Add($"minigame={Game1.currentMinigame?.GetType().Name ?? "none"} globalFade={Game1.globalFade}");
                    yield break;
                }
            }
            else if (Game1.currentMinigame != null)
            {
                result.Notes.Add($"an unknown minigame is open ({Game1.currentMinigame.GetType().Name})");
                yield break;
            }

            foreach (object step in Wait.Until(() => Game1.activeClickableMenu == null && !Game1.dialogueUp && !Game1.globalFade, MenuClearTimeoutMs, wait)) yield return step;
            if (!wait.Met)
            {
                result.Notes.Add($"a menu or dialogue stayed open before leaving (menu={Game1.activeClickableMenu?.GetType().Name ?? "none"} dialogueUp={Game1.dialogueUp} globalFade={Game1.globalFade})");
                yield break;
            }

            // The question a player gets when walking off the festival map, answered "yes"
            // through the dialog's own click handler on its OK button.
            if (!festival.TryStartEndFestivalDialogue(Game1.player) || Game1.activeClickableMenu is not ConfirmationDialog dialog)
            {
                result.Notes.Add($"the festival leave question did not open (menu={Game1.activeClickableMenu?.GetType().Name ?? "none"})");
                yield break;
            }
            Microsoft.Xna.Framework.Rectangle ok = dialog.okButton.bounds;
            dialog.receiveLeftClick(ok.Center.X, ok.Center.Y);
            result.Notes.Add($"confirmed leaving festival {festivalId}");

            // Arriving on the farm can start an ordinary event (in a fresh game, the pet adoption).
            // A skippable one is skipped as a player's skip button does; otherwise its dialogue
            // boxes are advanced.
            var handled = new List<string>();
            int dialogueClicks = 0;
            foreach (object step in Wait.Until(() =>
            {
                if (Game1.CurrentEvent is { isFestival: false } arrival)
                {
                    if (arrival.skippable && !handled.Contains($"skipped {arrival.id}"))
                    {
                        handled.Add($"skipped {arrival.id}");
                        arrival.skipEvent();
                    }
                    else if (!arrival.skippable && Game1.activeClickableMenu is DialogueBox box && AdvanceDialogue(box))
                    {
                        if (!handled.Contains($"advanced {arrival.id}")) handled.Add($"advanced {arrival.id}");
                        dialogueClicks++;
                    }
                }
                return Game1.CurrentEvent == null && !Game1.eventUp && !Game1.isWarping && !Game1.globalFade && !Game1.fadeToBlack
                    && Game1.currentLocation != null && Game1.currentLocation.currentEvent == null && Context.IsPlayerFree && Game1.player.freezePause <= 0;
            }, FestivalExitTimeoutMs, wait)) yield return step;
            result.Notes.Add(wait.Describe("the festival exit to finish", FestivalExitTimeoutMs));
            if (handled.Count > 0) result.Notes.Add($"events on arrival: {string.Join(", ", handled)} (dialogue clicks={dialogueClicks})");
            result.Notes.Add($"after leaving: location={Game1.currentLocation?.NameOrUniqueName ?? "none"} time={Game1.timeOfDay} day={Game1.season} {Game1.dayOfMonth} event={Game1.CurrentEvent?.id ?? "none"} eventUp={Game1.eventUp}");
            result.Ok = wait.Met;
        }

        internal static string DescribeFishingState()
        {
            return Game1.player?.CurrentTool is FishingRod rod
                ? $"usingTool={Game1.player.UsingTool} timingCast={rod.isTimingCast} inAir={rod.castedButBobberStillInAir} fishing={rod.isFishing} fishCaught={rod.fishCaught} menu={Game1.activeClickableMenu?.GetType().Name ?? "none"}"
                : $"tool={Game1.player?.CurrentTool?.QualifiedItemId ?? "none"}";
        }

        /// <summary>
        /// Sets the options that let a cast end in a catch and the loop recast without any input:
        /// a fast bite, an automatic hook, a skipped minigame, treasure collected automatically,
        /// the cast power left to the player, no bubble aiming and no stop time. The previous
        /// values are restored by the cleanup list.
        /// </summary>
        public static string ApplyRecastOptions(ModAccess mod, CleanupList cleanup, bool autoRecast)
        {
            return ApplyOptions(mod, cleanup, new (string, object)[]
            {
                ("Enabled", true),
                ("AutoRecast", autoRecast),
                ("AlwaysMaxCastPower", false),
                ("CastAtFishingBubbles", false),
                ("StopAutoRecastAtTime", 0),
                ("BiteFaster", true),
                ("HitAutomatically", true),
                ("SkipMinigame", true),
                ("TreasureAlwaysBeFound", false),
                ("AutoCollectFishingTreasure", true)
            });
        }

        /// <summary>Sets the options that leave a manual cast exactly as the player made it.</summary>
        public static string ApplyPlainCastOptions(ModAccess mod, CleanupList cleanup)
        {
            return ApplyOptions(mod, cleanup, new (string, object)[]
            {
                ("AutoRecast", false),
                ("AlwaysMaxCastPower", false),
                ("CastAtFishingBubbles", false)
            });
        }

        private static string ApplyOptions(ModAccess mod, CleanupList cleanup, IEnumerable<(string Name, object Value)> options)
        {
            foreach ((string name, object value) in options)
            {
                if (!mod.TrySetConfig(name, value, cleanup, out string error)) return error;
            }
            return null;
        }

        /// <summary>
        /// Puts a fishing rod in a normal inventory slot (adding a bamboo pole when the player
        /// has no rod) and selects it.
        /// </summary>
        public static bool TryEquipRod(out string detail)
        {
            Farmer player = Game1.player;
            if (player.TemporaryItem != null)
            {
                detail = $"the player holds a temporary item ({player.TemporaryItem.QualifiedItemId})";
                return false;
            }

            Item existing = player.Items.FirstOrDefault(item => item is FishingRod);
            int index = existing == null ? -1 : player.Items.IndexOf(existing);
            bool added = false;
            if (index < 0)
            {
                var rod = ItemRegistry.Create<FishingRod>(RodItemId);
                if (!player.addItemToInventoryBool(rod))
                {
                    detail = "the inventory has no room for a fishing rod";
                    return false;
                }
                index = player.Items.IndexOf(rod);
                added = true;
            }
            player.CurrentToolIndex = index;
            detail = $"rod={player.CurrentTool?.QualifiedItemId ?? "none"} slot={index} added={added}";
            return player.CurrentTool is FishingRod;
        }

        /// <summary>Stops any cast or catch of the current rod and frees the player.</summary>
        public static string StopFishing()
        {
            Farmer player = Game1.player;
            if (player?.CurrentTool is FishingRod rod && (rod.inUse() || rod.fishCaught || rod.pullingOutOfWater))
            {
                rod.doneFishing(player);
            }
            player?.completelyStopAnimatingOrDoingAction();
            if (player != null)
            {
                player.CanMove = true;
                player.UsingTool = false;
            }
            return null;
        }

        /// <summary>Warps to the Beach fishing spot facing the water and waits until the player can act.</summary>
        public static IEnumerable<object> GoToBeachSpot(StepResult result)
        {
            return GoToSpot(BeachLocation, BeachSpotTile, FacingDown, BeachNearTargetTile, result);
        }

        /// <summary>
        /// Warps to a fishing spot, waits until the player can act there, faces the water and
        /// checks that the short cast's target tile is fishable.
        /// </summary>
        public static IEnumerable<object> GoToSpot(string locationName, Point tile, int facing, Point target, StepResult result)
        {
            var wait = new WaitResult();
            if (Game1.activeClickableMenu != null)
            {
                result.Notes.Add($"closed a leftover {Game1.activeClickableMenu.GetType().Name}");
                Game1.exitActiveMenu();
            }
            if (Game1.currentLocation?.Name != locationName || Game1.player.TilePoint != tile)
            {
                Game1.warpFarmer(locationName, tile.X, tile.Y, facing);
            }
            foreach (object step in Wait.Until(() => Game1.currentLocation?.Name == locationName && !Game1.isWarping && !Game1.globalFade && Context.IsPlayerFree && Game1.player.TilePoint == tile, WarpTimeoutMs, wait)) yield return step;
            result.Notes.Add(wait.Describe($"the player at {locationName} ({tile.X},{tile.Y})", WarpTimeoutMs));
            if (!wait.Met)
            {
                result.Notes.Add($"location={Game1.currentLocation?.Name ?? "none"} tile=({Game1.player.TilePoint.X},{Game1.player.TilePoint.Y}) playerFree={Context.IsPlayerFree} event={Game1.CurrentEvent?.id ?? "none"} menu={Game1.activeClickableMenu?.GetType().Name ?? "none"}");
                yield break;
            }

            Game1.player.faceDirection(facing);
            Game1.player.Halt();
            bool fishable = Game1.currentLocation.isTileFishable(target.X, target.Y);
            result.Notes.Add($"near cast target ({target.X},{target.Y}) fishable={fishable}");
            result.Ok = fishable;
        }

        /// <summary>
        /// Enters a festival with the game's debug command and waits until the festival's own
        /// set-up has handed control to the player.
        /// </summary>
        public static IEnumerable<object> EnterFestival(string festivalId, string locationName, StepResult result)
        {
            var wait = new WaitResult();
            Game1.game1.parseDebugInput($"Festival {festivalId}");
            foreach (object step in Wait.Until(() => Game1.CurrentEvent?.isFestival == true && Game1.currentLocation?.Name == locationName, FestivalStartTimeoutMs, wait)) yield return step;
            result.Notes.Add(wait.Describe($"festival {festivalId} active in {locationName}", FestivalStartTimeoutMs));
            if (!wait.Met)
            {
                result.Notes.Add($"location={Game1.currentLocation?.Name ?? "none"} event={Game1.CurrentEvent?.id ?? "none"}");
                yield break;
            }

            Event festival = Game1.CurrentEvent;
            foreach (object step in Wait.Until(() => festival.playerControlSequence && !Game1.globalFade, SetUpTimeoutMs, wait)) yield return step;
            result.Notes.Add(wait.Describe($"the festival set-up to hand control to the player (sequence={festival.playerControlSequenceID ?? "null"})", SetUpTimeoutMs));
            result.Ok = wait.Met;
        }

        /// <summary>
        /// Starts the Fair's fishing minigame the way a player does: opens the booth question from
        /// the booth tile, answers "Play" in the dialogue box, and lets the game take the 50g and
        /// fade into the minigame. Ends when the minigame's start delay has passed and a cast is
        /// possible.
        /// </summary>
        public static IEnumerable<object> StartFairFishing(RecastScenario scenario, StepResult result)
        {
            Event festival = Game1.CurrentEvent;
            if (Game1.player.Money < FairBoothPrice)
            {
                Game1.player.Money = FairMoneyGiven;
            }
            int moneyBefore = Game1.player.Money;

            Point? boothTile = FindTile(Game1.currentLocation, "Buildings", FairBoothTileSheet, FairBoothTileIndexes);
            if (boothTile == null)
            {
                result.Notes.Add($"no fishing booth tile ({string.Join("/", FairBoothTileIndexes)} on '{FairBoothTileSheet}') in {Game1.currentLocation?.NameOrUniqueName}");
                yield break;
            }
            result.Notes.Add($"booth tile=({boothTile.Value.X},{boothTile.Value.Y})");
            festival.checkAction(new Location(boothTile.Value.X, boothTile.Value.Y), Game1.viewport, Game1.player);
            string questionKey = Game1.currentLocation?.lastQuestionKey;
            if (Game1.activeClickableMenu is not DialogueBox { isQuestion: true } || questionKey != FairBoothQuestionKey)
            {
                result.Notes.Add($"the booth action did not open the booth question (menu={Game1.activeClickableMenu?.GetType().Name ?? "none"} lastQuestionKey={questionKey ?? "null"})");
                yield break;
            }

            var answer = new StepResult();
            foreach (object step in AnswerQuestion(FairBoothPlayResponse, answer)) yield return step;
            result.Notes.AddRange(answer.Notes);
            if (!answer.Ok) yield break;

            var wait = new WaitResult();
            foreach (object step in Wait.Until(() => Game1.currentMinigame is FishingGame, MinigameStartTimeoutMs, wait)) yield return step;
            result.Notes.Add(wait.Describe("the fishing minigame to start from the booth answer", MinigameStartTimeoutMs));
            if (!wait.Met) yield break;
            result.Notes.Add($"money before={moneyBefore} after={Game1.player.Money}");

            var game = (FishingGame)Game1.currentMinigame;
            FieldInfo startTimer = typeof(FishingGame).GetField(FairStartTimerField, BindingFlags.Instance | BindingFlags.NonPublic);
            FieldInfo endTimer = typeof(FishingGame).GetField(FairGameEndTimerField, BindingFlags.Instance | BindingFlags.NonPublic);
            if (startTimer == null || endTimer == null)
            {
                result.Notes.Add($"missing member StardewValley.Minigames.FishingGame.{(startTimer == null ? FairStartTimerField : FairGameEndTimerField)}");
                yield break;
            }

            foreach (object step in Wait.Until(() => (int)startTimer.GetValue(game) <= 0 && !Game1.globalFade && Game1.activeClickableMenu == null && Game1.player.CurrentTool is FishingRod, MinigameReadyTimeoutMs, wait)) yield return step;
            result.Notes.Add(wait.Describe("the minigame start delay to pass", MinigameReadyTimeoutMs));
            if (!wait.Met)
            {
                result.Notes.Add($"timerToStart={startTimer.GetValue(game)} globalFade={Game1.globalFade} menu={Game1.activeClickableMenu?.GetType().Name ?? "none"} tool={Game1.player.CurrentTool?.QualifiedItemId ?? "none"}");
                yield break;
            }

            scenario.Running = () => ReferenceEquals(Game1.currentMinigame, game) && !game.gameDone && (int)endTimer.GetValue(game) > 0;
            result.Ok = true;
        }

        /// <summary>
        /// Starts the ice fishing contest the way a player does: answers "yes" to the host, which
        /// starts the main event, and advances every dialogue box the event opens until the
        /// contest hands control to the player. Then walks the player to the tile facing an ice
        /// hole.
        /// </summary>
        public static IEnumerable<object> StartIceContest(RecastScenario scenario, StepResult result)
        {
            Event festival = Game1.CurrentEvent;
            NPC host = festival.getActorByName(FestivalHostName);
            if (host == null)
            {
                result.Notes.Add($"the festival has no actor named {FestivalHostName}");
                yield break;
            }

            festival.answerDialogueQuestion(host, FestivalHostYesAnswer);
            int dialoguesAdvanced = 0;
            var timer = Stopwatch.StartNew();
            string stopReason = null;
            while (festival.playerControlSequenceID != IceFishingSequenceId)
            {
                if (Game1.CurrentEvent != festival)
                {
                    stopReason = $"the festival event changed to {Game1.CurrentEvent?.id ?? "none"}";
                    break;
                }
                if (timer.ElapsedMilliseconds >= MainEventTimeoutMs)
                {
                    stopReason = $"timed out after {MainEventTimeoutMs}ms at command {festival.CurrentCommand} '{festival.GetCurrentCommand()}'";
                    break;
                }

                if (Game1.activeClickableMenu is DialogueBox box)
                {
                    if (AdvanceDialogue(box)) dialoguesAdvanced++;
                }
                else if (Game1.activeClickableMenu != null)
                {
                    stopReason = $"the main event opened {Game1.activeClickableMenu.GetType().Name}, which the smoke cannot advance";
                    break;
                }
                yield return null;
            }
            result.Notes.Add($"main event: dialogue clicks={dialoguesAdvanced} after {timer.ElapsedMilliseconds}ms{(stopReason == null ? "" : $" stopped: {stopReason}")}");
            if (stopReason != null) yield break;

            Point start = Game1.player.TilePoint;
            result.Notes.Add($"contest start=({start.X},{start.Y}) facing={Game1.player.FacingDirection} (expected ({IceContestStartTile.X},{IceContestStartTile.Y}) facing {FacingUp})");

            var wait = new WaitResult();
            foreach (object step in Wait.Until(() => Game1.player.CurrentTool is FishingRod && !Game1.globalFade && Game1.activeClickableMenu == null && festival.festivalTimer > 0 && Game1.player.CanMove, ContestReadyTimeoutMs, wait)) yield return step;
            result.Notes.Add(wait.Describe("the contest to accept a cast", ContestReadyTimeoutMs));
            if (!wait.Met)
            {
                result.Notes.Add($"tool={Game1.player.CurrentTool?.QualifiedItemId ?? "none"} globalFade={Game1.globalFade} menu={Game1.activeClickableMenu?.GetType().Name ?? "none"} festivalTimer={festival.festivalTimer} canMove={Game1.player.CanMove}");
                yield break;
            }

            GameLocation location = Game1.currentLocation;
            if (!location.isTileFishable(IceHoleTile.X, IceHoleTile.Y))
            {
                result.Notes.Add($"the ice hole ({IceHoleTile.X},{IceHoleTile.Y}) is not fishable");
                yield break;
            }
            Game1.player.Position = new Vector2(IceHoleFacingTile.X, IceHoleFacingTile.Y) * 64f;
            Game1.player.faceDirection(FacingUp);
            Game1.player.Halt();
            result.Notes.Add($"moved to ({IceHoleFacingTile.X},{IceHoleFacingTile.Y}) facing up toward the hole ({IceHoleTile.X},{IceHoleTile.Y})");

            scenario.Running = () => festival.playerControlSequenceID == IceFishingSequenceId && festival.festivalTimer > 0;
            result.Ok = true;
        }

        /// <summary>
        /// Answers the open question dialogue box with the response whose key is given, the way a
        /// player's click does: the text is finished, the response is selected, and the box's own
        /// click handler sends the answer to the game.
        /// </summary>
        private static IEnumerable<object> AnswerQuestion(string responseKey, StepResult result)
        {
            var timer = Stopwatch.StartNew();
            while (timer.ElapsedMilliseconds < DialogueTimeoutMs)
            {
                if (Game1.activeClickableMenu is not DialogueBox { isQuestion: true } box)
                {
                    result.Notes.Add($"the question closed before it was answered (menu={Game1.activeClickableMenu?.GetType().Name ?? "none"})");
                    yield break;
                }

                if (!box.transitioning)
                {
                    if (box.characterIndexInDialogue < box.getCurrentString().Length - 1)
                    {
                        box.receiveLeftClick(0, 0);
                    }
                    else if (box.safetyTimer <= 0)
                    {
                        int index = Array.FindIndex(box.responses, response => response.responseKey == responseKey);
                        if (index < 0)
                        {
                            result.Notes.Add($"no response '{responseKey}' (responses: {string.Join(",", Array.ConvertAll(box.responses, response => response.responseKey))})");
                            yield break;
                        }
                        box.selectedResponse = index;
                        box.receiveLeftClick(0, 0);
                        result.Notes.Add($"answered '{responseKey}'");
                        result.Ok = true;
                        yield break;
                    }
                }
                yield return null;
            }
            result.Notes.Add($"the question was not answered within {DialogueTimeoutMs}ms");
        }

        /// <summary>
        /// Advances a dialogue box by one player click when it is ready for one; a question gets
        /// its first response. Returns whether a click was sent.
        /// </summary>
        private static bool AdvanceDialogue(DialogueBox box)
        {
            if (box.transitioning) return false;
            if (box.characterIndexInDialogue < box.getCurrentString().Length - 1)
            {
                box.receiveLeftClick(0, 0);
                return true;
            }
            if (box.safetyTimer > 0) return false;
            if (box.isQuestion)
            {
                if (box.responses.Length == 0) return false;
                box.selectedResponse = 0;
            }
            box.receiveLeftClick(0, 0);
            return true;
        }

        /// <summary>Finds the first tile on a layer that uses one of the given indexes from the given tile sheet.</summary>
        private static Point? FindTile(GameLocation location, string layerId, string tileSheetId, int[] indexes)
        {
            Layer layer = location?.Map?.GetLayer(layerId);
            if (layer == null) return null;
            for (int y = 0; y < layer.LayerHeight; y++)
            {
                for (int x = 0; x < layer.LayerWidth; x++)
                {
                    if (Array.IndexOf(indexes, location.getTileIndexAt(x, y, layerId, tileSheetId)) >= 0)
                    {
                        return new Point(x, y);
                    }
                }
            }
            return null;
        }
    }
}
