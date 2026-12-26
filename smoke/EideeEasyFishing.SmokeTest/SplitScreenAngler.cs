using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Microsoft.Xna.Framework;
using StardewModdingAPI;
using StardewValley;
using StardewValley.Tools;

namespace EideeEasyFishing.SmokeTest
{
    /// <summary>One side of the co-op fishing check. Only advance Play in this player's screen.</summary>
    internal sealed class SplitScreenAngler
    {
        private readonly bool _host;
        private readonly string _bait;
        private readonly string _tackle;
        private readonly Point _spot;
        private Point _landing;
        private string _catch;
        private uint _casts;
        private string _state = "waiting for the Beach";

        private bool Ready { get; set; }
        private uint _syncedCast;
        public bool Synced => _syncedCast == 2;
        public bool StopRequested { get; set; }
        public bool Stopped { get; private set; }
        public bool Continued { get; private set; }
        public bool HoldingCatch { get; private set; }
        public string Detail => $"{(_host ? "host" : "guest")} casts={_casts} firstCatch={_catch ?? "none"} " +
            $"bait={_bait} tackle={_tackle} lastSyncedCast={_syncedCast} stopped={Stopped} holdingCatch={HoldingCatch} {_state}";

        public SplitScreenAngler(bool host)
        {
            _host = host;
            _spot = Scenarios.BeachSpotTile;
            if (!host) _spot.X--;
            _bait = host ? "(O)685" : "(O)DeluxeBait";
            _tackle = host ? "(O)695" : "(O)686";
        }

        private bool Matches(FishingRod rod) =>
            rod?.GetBait()?.QualifiedItemId == _bait && rod.attachments[1]?.QualifiedItemId == _tackle;

        private static Point Landing(FishingRod rod) => new((int)(rod.bobber.X / 64), (int)(rod.bobber.Y / 64));

        private static Farmer OtherFarmer() =>
            Game1.getOnlineFarmers().Single(f => f.UniqueMultiplayerID != Game1.player.UniqueMultiplayerID);

        public IEnumerable<object> Play(CheckContext context, ModAccess mod, SplitScreenAngler other)
        {
            var result = new StepResult();
            var water = new Point(_spot.X, _spot.Y + 2);
            foreach (object step in Scenarios.GoToSpot(Scenarios.BeachLocation, _spot, Spots.FacingDown, water, result))
                yield return step;
            if (!result.Ok) throw new InvalidOperationException(result.Describe());

            var rod = ItemRegistry.Create<FishingRod>("(T)IridiumRod");
            rod.attachments[0] = ItemRegistry.Create<StardewValley.Object>(_bait, 10);
            rod.attachments[1] = ItemRegistry.Create<StardewValley.Object>(_tackle);
            Game1.player.Items[Game1.player.CurrentToolIndex] = rod;

            // A tool's net events can only be observed after the tool itself has replicated.
            _state = "waiting for the other player and rod to arrive";
            while (OtherFarmer().currentLocation != Game1.currentLocation || !other.Matches(OtherFarmer().CurrentTool as FishingRod))
                yield return null;
            Ready = true;
            _state = "waiting for the other angler";
            while (!other.Ready) yield return null;

            // Start exactly one cast in each screen. The game releases it with no key held.
            // All subsequent casts must come from the mod.
            uint before = Game1.stats.TimesFished;
            var syncWait = new Stopwatch();
            Game1.player.BeginUsingTool();
            if (!rod.isTimingCast) throw new InvalidOperationException("the initial cast didn't start");
            while (true)
            {
                yield return null;
                _casts = Game1.stats.TimesFished - before;
                _state = Scenarios.DescribeFishingState();
                if (Game1.player.CurrentTool != rod || !Matches(rod))
                    throw new InvalidOperationException("the local rod, bait or tackle changed");
                if (!mod.TryGetAutoRecastRod(out object armed, out string error)) throw new InvalidOperationException(error);
                if (armed != (Stopped ? null : rod))
                {
                    context.Fail($"wrong auto-recast state on screen {Context.ScreenId}: " +
                        (armed == null ? "off" : armed == rod ? "armed after stop" : "another rod") + $" | {Detail}");
                    yield break;
                }

                if (_casts == 1 && (rod.pullingOutOfWater || rod.fishCaught)) _catch ??= rod.whichFish?.QualifiedItemId;
                if (_casts < 1) continue;
                if (_casts > 1 && _catch == null) throw new InvalidOperationException("no completed pull before the first recast");
                if (_casts > 3 || (_casts > 2 && (!_host || !other.Stopped)))
                    throw new InvalidOperationException("unexpected additional cast");
                HoldingCatch = rod.fishCaught && rod.whichFish != null;
                if (!rod.isFishing || rod.castedButBobberStillInAir) continue;

                // Keep the recasts in the water until both sides see the other's actual rod
                // over the network. Let both get a second bite after the guest cancels.
                if ((_casts == 1 && (_syncedCast == 0 || other._syncedCast == 0)) ||
                    (_casts == 2 && !Stopped && !other.Stopped) || _casts == 3)
                    rod.timeUntilFishingBite = 1e9f;
                _landing = Landing(rod);
                if (!Game1.currentLocation.isTileFishable(_landing.X, _landing.Y))
                    throw new InvalidOperationException($"the bobber landed off water at {_landing}");
                Continued = _host && _casts == 3;
                var peer = OtherFarmer();
                var remote = peer.CurrentTool as FishingRod;
                _state = $"landing={_landing} peer={peer.currentLocation?.Name} rod={remote?.QualifiedItemId} " +
                    $"bait={remote?.GetBait()?.QualifiedItemId} tackle={remote?.attachments[1]?.QualifiedItemId} using={peer.UsingTool} fishing={remote?.isFishing} bobber={remote?.bobber.Value}";
                if (_casts < 3 && other._casts == _casts && peer.currentLocation == Game1.currentLocation && remote?.isFishing == true && other.Matches(remote)
                    && other._landing != Point.Zero && Landing(remote) == other._landing)
                {
                    _syncedCast = _casts;
                    syncWait.Reset();
                }
                if (other._casts == _casts && _casts < 3 && _syncedCast != _casts)
                {
                    syncWait.Start();
                    if (syncWait.ElapsedMilliseconds > 15000)
                    {
                        context.Fail($"cast {_casts} didn't synchronize | {Detail} | {other.Detail}");
                        yield break;
                    }
                }

                if (StopRequested && !Stopped)
                {
                    if (!ModButtonPress.TryRaise(context.Helper, SButton.DPadRight, out error))
                        throw new InvalidOperationException(error);
                    Stopped = true;
                }
            }
        }
    }
}
