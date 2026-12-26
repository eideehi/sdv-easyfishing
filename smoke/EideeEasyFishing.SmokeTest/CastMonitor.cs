using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Microsoft.Xna.Framework;
using StardewModdingAPI;
using StardewValley;
using StardewValley.Tools;

namespace EideeEasyFishing.SmokeTest
{
    /// <summary>One cast attempt of the local player's fishing rod, as the cast monitor saw it.</summary>
    internal sealed class CastRecord
    {
        public int Index { get; init; }

        /// <summary>The game update count (<c>Game1.ticks</c>) when the rod started the attempt.</summary>
        public int StartTick { get; init; }

        /// <summary>Whether the cast driver was pressing the use-tool button for this attempt.</summary>
        public bool Manual { get; init; }

        public string Location { get; init; }

        public FishingRod Rod { get; init; }

        /// <summary>The rod's casting power on the first tick the cast was released (casting or in the air).</summary>
        public float? ReleasePower { get; set; }

        /// <summary>The bobber position on the first tick fishing started.</summary>
        public Vector2? LandingPixel { get; set; }

        public Point? LandingTile => LandingPixel is { } pixel ? new Point((int)(pixel.X / 64f), (int)(pixel.Y / 64f)) : null;

        public bool LandingFishable { get; set; }

        /// <summary>Whether the rod pulled a catch out of the water after this cast.</summary>
        public bool Caught { get; set; }

        public string CaughtItem { get; set; }

        /// <summary>Why the attempt ended without the bobber landing, or null.</summary>
        public string EndedWithoutLanding { get; set; }

        /// <summary>Whether the attempt has a final outcome: it landed, or ended without landing.</summary>
        public bool Finished => LandingPixel != null || EndedWithoutLanding != null;

        public string Describe()
        {
            string landing = LandingTile is { } tile ? $"({tile.X},{tile.Y}) pixel=({LandingPixel.Value.X:F0},{LandingPixel.Value.Y:F0}) fishable={LandingFishable}" : EndedWithoutLanding ?? "not yet";
            return $"#{Index} {(Manual ? "manual" : "automatic")} tick={StartTick} power={(ReleasePower?.ToString("R") ?? "none")} landing={landing}" +
                $"{(Caught ? $" caught={CaughtItem ?? "?"}" : "")}";
        }
    }

    /// <summary>What the rod was told when a catch was pulled out of the water.</summary>
    internal sealed class PullRecord
    {
        public int Tick { get; init; }
        public string FishId { get; init; }
        public bool WasPerfect { get; init; }
        public int Count { get; init; }
        public bool FromFishPond { get; init; }
        public bool TreasureCaught { get; init; }

        public string Describe() => $"pull tick={Tick} fish={FishId} count={Count} perfect={WasPerfect} fromFishPond={FromFishPond} treasure={TreasureCaught}";
    }

    /// <summary>
    /// Records every cast attempt of the local player's fishing rod. Every way a cast starts
    /// (the player's tool input, the Fair minigame, a mod calling the rod directly) goes through
    /// <c>FishingRod.beginUsing</c>, so a postfix there sees attempts that start and end between
    /// two update ticks. The release power, landing tile and catch are filled in from the rod's
    /// state on the following update ticks.
    /// </summary>
    internal static class CastMonitor
    {
        private static readonly List<CastRecord> Records = new();
        private static InputDriver _input;
        private static bool _wasTimingCast;

        public static string InstallError { get; private set; } = "not installed";

        /// <summary>The number of times the rod entered its timing cast, counted per update tick.</summary>
        public static int TimingCastStarts { get; private set; }

        public static IReadOnlyList<CastRecord> All => Records;

        // A bite time far beyond any check's length.
        private const float HeldOffBiteMs = 1e9f;

        /// <summary>
        /// While set, the landed bobber of the player's rod never gets a bite: its bite time is
        /// pushed out on every update tick.
        /// </summary>
        public static bool HoldBiteOff { get; set; }

        /// <summary>Why the catch recorder could not be installed, or null.</summary>
        public static string PullInstallError { get; private set; } = "not installed";

        /// <summary>The newest catch pulled out of the water by the player's rod, or null.</summary>
        public static PullRecord LastPull { get; private set; }

        public static void Install(Harmony harmony, InputDriver input)
        {
            _input = input;
            try
            {
                var method = AccessTools.Method(typeof(FishingRod), nameof(FishingRod.beginUsing), new[] { typeof(GameLocation), typeof(int), typeof(int), typeof(Farmer) });
                if (method == null)
                {
                    InstallError = "missing member StardewValley.Tools.FishingRod.beginUsing(GameLocation, int, int, Farmer)";
                    return;
                }
                harmony.Patch(method, postfix: new HarmonyMethod(typeof(CastMonitor), nameof(BeginUsingPostfix)));
                InstallError = null;
            }
            catch (Exception ex)
            {
                InstallError = $"the cast monitor could not be installed: {ex.GetType().Name}: {ex.Message}";
            }

            try
            {
                var pull = AccessTools.Method(typeof(FishingRod), nameof(FishingRod.pullFishFromWater));
                if (pull == null)
                {
                    PullInstallError = "missing member StardewValley.Tools.FishingRod.pullFishFromWater";
                    return;
                }
                harmony.Patch(pull, prefix: new HarmonyMethod(typeof(CastMonitor), nameof(PullFishFromWaterPrefix)));
                PullInstallError = null;
            }
            catch (Exception ex)
            {
                PullInstallError = $"the catch recorder could not be installed: {ex.GetType().Name}: {ex.Message}";
            }
        }

        // Runs inside the game's catch code, so it must never throw.
        private static void PullFishFromWaterPrefix(FishingRod __instance, string fishId, bool treasureCaught, bool wasPerfect, bool fromFishPond, int numCaught)
        {
            try
            {
                if (Context.ScreenId != 0 || !ReferenceEquals(__instance, Game1.player?.CurrentTool)) return;
                LastPull = new PullRecord { Tick = Game1.ticks, FishId = fishId, Count = numCaught, WasPerfect = wasPerfect, FromFishPond = fromFishPond, TreasureCaught = treasureCaught };
            }
            catch
            {
                // A missed record shows up in the check that needed it.
            }
        }

        // Runs inside the game's cast code, so it must never throw.
        private static void BeginUsingPostfix(FishingRod __instance, Farmer who)
        {
            try
            {
                if (Context.ScreenId != 0 || !ReferenceEquals(who, Game1.player)) return;
                // A new attempt can begin on the same tick that the old one lands off water.
                if (Records.LastOrDefault() is { Finished: false, ReleasePower: not null } previous)
                    previous.EndedWithoutLanding = "another cast began before fishing started";

                Records.Add(new CastRecord
                {
                    Index = Records.Count,
                    StartTick = Game1.ticks,
                    Manual = _input?.ManualCastPending ?? false,
                    Location = who.currentLocation?.NameOrUniqueName,
                    Rod = __instance
                });
            }
            catch
            {
                // A missed record shows up as a missing cast in the check that needed it.
            }
        }

        /// <summary>Fills in the newest attempt from the rod's state. Called once per update tick.</summary>
        public static void Update()
        {
            if (HoldBiteOff && Game1.player?.CurrentTool is FishingRod held && held.isFishing && !held.isNibbling && !held.hit)
            {
                held.timeUntilFishingBite = HeldOffBiteMs;
            }

            if (Game1.player?.CurrentTool is FishingRod current)
            {
                if (current.isTimingCast && !_wasTimingCast) TimingCastStarts++;
                _wasTimingCast = current.isTimingCast;
            }
            else
            {
                _wasTimingCast = false;
            }

            CastRecord record = Records.LastOrDefault();
            if (record == null) return;
            FishingRod rod = record.Rod;

            bool released = rod.isCasting || rod.castedButBobberStillInAir;
            if (record.ReleasePower == null && released && !rod.isTimingCast)
            {
                record.ReleasePower = rod.castingPower;
            }

            if (record.LandingPixel == null && record.EndedWithoutLanding == null)
            {
                if (rod.isFishing && !rod.castedButBobberStillInAir)
                {
                    Vector2 pixel = rod.bobber.Value;
                    record.LandingPixel = pixel;
                    record.LandingFishable = Game1.player.currentLocation?.isTileFishable((int)(pixel.X / 64f), (int)(pixel.Y / 64f)) == true;
                }
                else if (Game1.ticks > record.StartTick && !rod.isTimingCast && !released && !rod.isFishing && !rod.fishCaught && !rod.pullingOutOfWater)
                {
                    record.EndedWithoutLanding = record.ReleasePower == null
                        ? "ended before the bobber left the rod"
                        : "the bobber came down without fishing starting";
                }
            }

            // The pull-out animation lasts many ticks, unlike the held-up catch, which an
            // automatic hand-over can end within the tick it starts.
            if (!record.Caught && record.LandingPixel != null && (rod.pullingOutOfWater || rod.fishCaught) && rod.whichFish != null)
            {
                record.Caught = true;
                record.CaughtItem = rod.whichFish?.QualifiedItemId;
            }
        }

        /// <summary>The attempts after the given one, in order.</summary>
        public static IEnumerable<CastRecord> After(CastRecord record)
        {
            return Records.Where(candidate => candidate.Index > record.Index);
        }
    }
}
