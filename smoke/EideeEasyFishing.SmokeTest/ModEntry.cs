using System;
using HarmonyLib;
using StardewModdingAPI;
using StardewValley.Menus;

namespace EideeEasyFishing.SmokeTest
{
    /// <summary>
    /// In-game smoke checks for Eidee Easy Fishing. The mod stays inert unless the game was
    /// launched with <c>--eef-smoke-run</c>; then it guards against saves and achievements,
    /// builds an unsaved world, runs the requested checks and quits.
    /// </summary>
    internal class ModEntry : Mod
    {
        public override void Entry(IModHelper helper)
        {
            RunArguments arguments = RunArguments.Parse(Environment.GetCommandLineArgs());
            if (!arguments.IsActive)
            {
                Monitor.Log($"EEF smoke test inactive: {RunArguments.RunFlag} is not on the command line.", LogLevel.Info);
                return;
            }

            TitleMenu.SkipSplashScreens = true;
            // The runner keeps itself alive through its event subscriptions.
            var runner = new SmokeRunner(helper, Monitor, arguments);
            runner.Start(new Harmony(ModManifest.UniqueID));
        }
    }
}
