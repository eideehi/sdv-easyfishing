using System;
using System.Reflection;
using HarmonyLib;
using Microsoft.Xna.Framework;
using StardewModdingAPI;
using StardewValley;
using StardewValley.Locations;

namespace EideeEasyFishing
{
    // Temporary diagnostic logging. These patches observe the game's result and debris creation;
    // they do not call getFish, fire a network event, or modify the game state.
    internal static class IslandWalnutDiagnostics
    {
        private static IMonitor _monitor;
        private static Func<ModConfig> _config;

        public static void Install(IMonitor monitor, Func<ModConfig> config, string modId)
        {
            _monitor = monitor;
            _config = config;
            try
            {
                var harmony = new Harmony(modId + ".walnut-diagnostics");
                var result = new HarmonyMethod(typeof(IslandWalnutDiagnostics), nameof(LogFishResult));
                foreach (var type in new[] { typeof(IslandLocation), typeof(IslandSouthEast) })
                {
                    var method = type.GetMethod("getFish", BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
                    if (method == null) throw new MissingMethodException(type.FullName, "getFish");
                    harmony.Patch(method, postfix: result);
                }
                var drop = typeof(Game1).GetMethod(nameof(Game1.createItemDebris), new[]
                    { typeof(Item), typeof(Vector2), typeof(int), typeof(GameLocation), typeof(int), typeof(bool) });
                if (drop == null) throw new MissingMethodException(typeof(Game1).FullName, "createItemDebris");
                harmony.Patch(drop, postfix: new HarmonyMethod(typeof(IslandWalnutDiagnostics), nameof(LogDebris)));
                monitor.Log("[Walnut diagnostic] Multiplayer logging enabled; observed debris is not necessarily from fishing.", LogLevel.Info);
            }
            catch (Exception ex)
            {
                monitor.Log($"[Walnut diagnostic] Could not install all diagnostic hooks: {ex}", LogLevel.Warn);
            }
        }

        private static bool Enabled => Context.IsWorldReady && Game1.IsMultiplayer &&
                                       _config != null && _config().Enabled && _config().ShowIslandWalnutChance;

        public static void LogPrediction(IMonitor monitor, GameLocation location, Vector2 tile, IslandCatchOutcome outcome)
        {
            if (!Enabled || location is not IslandLocation) return;
            Game1.player.team.limitedNutDrops.TryGetValue("IslandFishing", out int count);
            var pool = location is IslandSouthEast southeast ? southeast.fishedWalnut.Value.ToString() : "n/a";
            double roll = Utility.CreateRandom(Game1.stats.DaysPlayed, Game1.stats.TimesFished, Game1.uniqueIDForThisGame).NextDouble();
            monitor.Log($"[Walnut diagnostic] prediction role={(Game1.IsMasterGame ? "host" : "farmhand")} location={location.Name} tile={tile.X:F2},{tile.Y:F2} timesFished={Game1.stats.TimesFished} roll={roll:F6} islandFishingCount={count} poolCollected={pool} outcome={outcome}", LogLevel.Info);
        }

        private static void LogFishResult(IslandLocation __instance, Farmer who, Vector2 bobberTile, Item __result, MethodBase __originalMethod)
        {
            if (!Enabled || who != Game1.player || (__instance is IslandSouthEast && __originalMethod.DeclaringType == typeof(IslandLocation))) return;
            Game1.player.team.limitedNutDrops.TryGetValue("IslandFishing", out int count);
            var pool = __instance is IslandSouthEast southeast ? southeast.fishedWalnut.Value.ToString() : "n/a";
            _monitor.Log($"[Walnut diagnostic] actual getFish role={(Game1.IsMasterGame ? "host" : "farmhand")} location={__instance.Name} tile={bobberTile.X:F2},{bobberTile.Y:F2} timesFished={Game1.stats.TimesFished} returned={__result?.QualifiedItemId ?? "null (rod may substitute trash)"} islandFishingCount={count} poolCollected={pool}", LogLevel.Info);
        }

        private static void LogDebris(Item item, Vector2 pixelOrigin, GameLocation location, Debris __result)
        {
            if (!Enabled || item?.QualifiedItemId != "(O)73" || (location ?? Game1.currentLocation) is not IslandLocation island) return;
            _monitor.Log($"[Walnut diagnostic] actual walnut debris creation role={(Game1.IsMasterGame ? "host" : "farmhand")} location={island.Name} tile={pixelOrigin.X / 64f:F2},{pixelOrigin.Y / 64f:F2} created={__result != null}; source not necessarily fishing", LogLevel.Info);
        }
    }
}
