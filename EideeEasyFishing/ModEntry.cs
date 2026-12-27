using System;
using System.Linq;
using GenericModConfigMenu;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewModdingAPI.Utilities;
using StardewValley.Constants;
using StardewValley.Enchantments;
using StardewValley;
using StardewValley.Menus;
using StardewValley.Tools;

namespace EideeEasyFishing
{
    internal class ModEntry : Mod
    {
        private ModConfig _config;
        private ModConfigKeys _keys;
        private PerScreen<FishingSession> _sessions;

        internal ModConfig Config => _config;
        internal ModConfigKeys Keys => _keys;
        internal FishingRod AutoRecastRod => _sessions.Value.AutoRecastRod;

        private void ApplyConfig(ModConfig config)
        {
            config.Controls ??= new ModConfigRawKeys();
            _config = config;
            _keys = config.Controls.ParseControls();
        }

        public override void Entry(IModHelper helper)
        {
            I18n.Init(helper.Translation);

            ApplyConfig(helper.ReadConfig<ModConfig>());
            _sessions = new PerScreen<FishingSession>(() => new FishingSession(this));

            helper.Events.Display.MenuChanged += (_, e) => _sessions.Value.OnMenuChanged(e);
            helper.Events.Display.RenderedHud += (_, e) => _sessions.Value.OnRenderedHud(e);
            helper.Events.Display.RenderedWorld += (_, e) => _sessions.Value.OnRenderedWorld(e);
            helper.Events.GameLoop.UpdateTicked += (_, _) => _sessions.Value.OnUpdateTicked();
            helper.Events.Input.ButtonPressed += OnButtonPressed;
            helper.Events.GameLoop.GameLaunched += OnGameLaunched;
            helper.Events.GameLoop.Saving += (_, _) => _sessions.Value.RestoreSwap();
            helper.Events.GameLoop.DayEnding += (_, _) => _sessions.Value.Reset();
            helper.Events.GameLoop.ReturnedToTitle += (_, _) => _sessions.Value = new FishingSession(this);
            helper.Events.Player.Warped += (_, e) =>
            {
                if (e.IsLocalPlayer) _sessions.Value.Reset();
            };
        }

        private void OnGameLaunched(object sender, GameLaunchedEventArgs e)
        {
            var configMenu = Helper.ModRegistry.GetApi<IGenericModConfigMenuApi>("spacechase0.GenericModConfigMenu");
            if (configMenu == null) return;

            configMenu.Register(
                mod: ModManifest,
                reset: () => ApplyConfig(new ModConfig()),
                save: () => Helper.WriteConfig(_config));

            configMenu.AddSectionTitle(
                mod: ModManifest,
                text: I18n.Config_Section_General_Name);

            configMenu.AddBoolOption(
                mod: ModManifest,
                name: I18n.Config_Enabled_Name,
                tooltip: I18n.Config_Enabled_Description,
                getValue: () => _config.Enabled,
                setValue: value => _config.Enabled = value);

            configMenu.AddBoolOption(
                mod: ModManifest,
                name: I18n.Config_BiteFaster_Name,
                tooltip: I18n.Config_BiteFaster_Description,
                getValue: () => _config.BiteFaster,
                setValue: value => _config.BiteFaster = value);

            configMenu.AddBoolOption(
                mod: ModManifest,
                name: I18n.Config_HitAutomatically_Name,
                tooltip: I18n.Config_HitAutomatically_Description,
                getValue: () => _config.HitAutomatically,
                setValue: value => _config.HitAutomatically = value);

            configMenu.AddBoolOption(
                mod: ModManifest,
                name: I18n.Config_TreasureAlwaysBeFound_Name,
                tooltip: I18n.Config_TreasureAlwaysBeFound_Description,
                getValue: () => _config.TreasureAlwaysBeFound,
                setValue: value => _config.TreasureAlwaysBeFound = value);

            configMenu.AddBoolOption(
                mod: ModManifest,
                name: I18n.Config_AlwaysGoldenTreasure_Name,
                tooltip: I18n.Config_AlwaysGoldenTreasure_Description,
                getValue: () => _config.AlwaysGoldenTreasure,
                setValue: value => _config.AlwaysGoldenTreasure = value);

            configMenu.AddBoolOption(
                mod: ModManifest,
                name: I18n.Config_AlwaysCaughtDoubleFish_Name,
                tooltip: I18n.Config_AlwaysCaughtDoubleFish_Description,
                getValue: () => _config.AlwaysCaughtDoubleFish,
                setValue: value => _config.AlwaysCaughtDoubleFish = value);

            configMenu.AddBoolOption(
                mod: ModManifest,
                name: I18n.Config_CaughtDoubleFishOnAnyBait_Name,
                tooltip: I18n.Config_CaughtDoubleFishOnAnyBait_Description,
                getValue: () => _config.CaughtDoubleFishOnAnyBait,
                setValue: value => _config.CaughtDoubleFishOnAnyBait = value);

            configMenu.AddBoolOption(
                mod: ModManifest,
                name: I18n.Config_AlwaysMagicBait_Name,
                tooltip: I18n.Config_AlwaysMagicBait_Description,
                getValue: () => _config.AlwaysMagicBait,
                setValue: value => _config.AlwaysMagicBait = value);

            configMenu.AddBoolOption(
                mod: ModManifest,
                name: I18n.Config_AlwaysCuriosityLure_Name,
                tooltip: I18n.Config_AlwaysCuriosityLure_Description,
                getValue: () => _config.AlwaysCuriosityLure,
                setValue: value => _config.AlwaysCuriosityLure = value);

            configMenu.AddBoolOption(
                mod: ModManifest,
                name: I18n.Config_AlwaysMaxCastPower_Name,
                tooltip: I18n.Config_AlwaysMaxCastPower_Description,
                getValue: () => _config.AlwaysMaxCastPower,
                setValue: value => _config.AlwaysMaxCastPower = value);

            configMenu.AddBoolOption(
                mod: ModManifest,
                name: I18n.Config_CastAtFishingBubbles_Name,
                tooltip: I18n.Config_CastAtFishingBubbles_Description,
                getValue: () => _config.CastAtFishingBubbles,
                setValue: value => _config.CastAtFishingBubbles = value);

            configMenu.AddBoolOption(
                mod: ModManifest,
                name: I18n.Config_WidenBubbleCastAssist_Name,
                tooltip: I18n.Config_WidenBubbleCastAssist_Description,
                getValue: () => _config.WidenBubbleCastAssist,
                setValue: value => _config.WidenBubbleCastAssist = value);

            configMenu.AddBoolOption(
                mod: ModManifest,
                name: I18n.Config_ShowFishingBubbleMarker_Name,
                tooltip: I18n.Config_ShowFishingBubbleMarker_Description,
                getValue: () => _config.ShowFishingBubbleMarker,
                setValue: value => _config.ShowFishingBubbleMarker = value);

            configMenu.AddBoolOption(
                mod: ModManifest,
                name: I18n.Config_AutoRecast_Name,
                tooltip: I18n.Config_AutoRecast_Description,
                getValue: () => _config.AutoRecast,
                setValue: value => _config.AutoRecast = value);

            configMenu.AddNumberOption(
                mod: ModManifest,
                name: I18n.Config_StopAutoRecastAtTime_Name,
                tooltip: I18n.Config_StopAutoRecastAtTime_Description,
                getValue: () => StopTimeToStep(_config.StopAutoRecastAtTime),
                setValue: value => _config.StopAutoRecastAtTime = StopTimeStepToTime((int)value),
                min: 0,
                max: 120,
                interval: 1,
                formatValue: value => value <= 0
                    ? I18n.Config_StopAutoRecastAtTime_Disabled()
                    : Game1.getTimeOfDayString(StopTimeStepToTime((int)value)));

            configMenu.AddBoolOption(
                mod: ModManifest,
                name: I18n.Config_AutoCollectFishingTreasure_Name,
                tooltip: I18n.Config_AutoCollectFishingTreasure_Description,
                getValue: () => _config.AutoCollectFishingTreasure,
                setValue: value => _config.AutoCollectFishingTreasure = value);

            configMenu.AddSectionTitle(
                mod: ModManifest,
                text: I18n.Config_Section_Minigame_Name);

            configMenu.AddBoolOption(
                mod: ModManifest,
                name: I18n.Config_SkipMinigame_Name,
                tooltip: I18n.Config_SkipMinigame_Description,
                getValue: () => _config.SkipMinigame,
                setValue: value => _config.SkipMinigame = value);

            configMenu.AddBoolOption(
                mod: ModManifest,
                name: I18n.Config_FishEasyCaught_Name,
                tooltip: I18n.Config_FishEasyCaught_Description,
                getValue: () => _config.FishEasyCaught,
                setValue: value => _config.FishEasyCaught = value);

            configMenu.AddBoolOption(
                mod: ModManifest,
                name: I18n.Config_TreasureEasyCaught_Name,
                tooltip: I18n.Config_TreasureEasyCaught_Description,
                getValue: () => _config.TreasureEasyCaught,
                setValue: value => _config.TreasureEasyCaught = value);

            configMenu.AddBoolOption(
                mod: ModManifest,
                name: I18n.Config_AlwaysSonarBobber_Name,
                tooltip: I18n.Config_AlwaysSonarBobber_Description,
                getValue: () => _config.AlwaysSonarBobber,
                setValue: value => _config.AlwaysSonarBobber = value);

            configMenu.AddBoolOption(
                mod: ModManifest,
                name: I18n.Config_AlwaysMaxFishQuality_Name,
                tooltip: I18n.Config_AlwaysMaxFishQuality_Description,
                getValue: () => _config.AlwaysMaxFishQuality,
                setValue: value => _config.AlwaysMaxFishQuality = value);

            configMenu.AddBoolOption(
                mod: ModManifest,
                name: I18n.Config_AlwaysMaxFishSize_Name,
                tooltip: I18n.Config_AlwaysMaxFishSize_Description,
                getValue: () => _config.AlwaysMaxFishSize,
                setValue: value => _config.AlwaysMaxFishSize = value);

            configMenu.AddNumberOption(
                mod: ModManifest,
                name: I18n.Config_FishMovementSpeedMultiplier_Name,
                tooltip: I18n.Config_FishMovementSpeedMultiplier_Description,
                getValue: () => _config.FishMovementSpeedMultiplier,
                setValue: value => _config.FishMovementSpeedMultiplier = value);

            configMenu.AddNumberOption(
                mod: ModManifest,
                name: I18n.Config_ProgressBarDecreaseMultiplier_Name,
                tooltip: I18n.Config_ProgressBarDecreaseMultiplier_Description,
                getValue: () => _config.ProgressBarDecreaseMultiplier,
                setValue: value => _config.ProgressBarDecreaseMultiplier = value);

            configMenu.AddNumberOption(
                mod: ModManifest,
                name: I18n.Config_ProgressBarIncreaseMultiplier_Name,
                tooltip: I18n.Config_ProgressBarIncreaseMultiplier_Description,
                getValue: () => _config.ProgressBarIncreaseMultiplier,
                setValue: value => _config.ProgressBarIncreaseMultiplier = value);

            configMenu.AddNumberOption(
                mod: ModManifest,
                name: I18n.Config_TreasureCatchSpeedMultiplier_Name,
                tooltip: I18n.Config_TreasureCatchSpeedMultiplier_Description,
                getValue: () => _config.TreasureCatchSpeedMultiplier,
                setValue: value => _config.TreasureCatchSpeedMultiplier = value);
        }

        private static int StopTimeStepToTime(int step)
        {
            if (step <= 0) return 0;

            var minutes = (step - 1) * 10;
            var time = 600 + (minutes / 60) * 100 + (minutes % 60);
            return Math.Min(time, 2550);
        }

        private static int StopTimeToStep(int time)
        {
            time = FishingSession.GetEffectiveStopTime(time);
            if (time == 0) return 0;

            return ((time / 100 - 6) * 60 + time % 100) / 10 + 1;
        }

        private void OnButtonPressed(object sender, ButtonPressedEventArgs args)
        {
            if (!Context.IsWorldReady) return;

            if (args.Button == _keys.ReloadConfig)
            {
                ApplyConfig(Helper.ReadConfig<ModConfig>());
                Game1.addHUDMessage(new HUDMessage(I18n.Message_Config_Reload(), HUDMessage.error_type)
                {
                    noIcon = true,
                    timeLeft = HUDMessage.defaultTime
                });
            }
            else if (args.Button == _keys.ToggleMod)
            {
                _config.Enabled = !_config.Enabled;
                if (!_config.Enabled) _sessions.Value.Disable();
                Helper.WriteConfig(_config);

                var text = _config.Enabled ? I18n.Message_Mod_Enabled() : I18n.Message_Mod_Disabled();
                Game1.addHUDMessage(new HUDMessage(text, HUDMessage.error_type)
                {
                    noIcon = true,
                    timeLeft = HUDMessage.defaultTime
                });
            }
            else if (args.Button != SButton.None && args.Button == _keys.StopAutoRecast)
            {
                _sessions.Value.CancelAutoRecast();
                return;
            }

            if (_config.Enabled && AutoRecastRod != null && IsAutoRecastCancelInput(args.Button))
                _sessions.Value.CancelAutoRecast();
        }

        private static bool IsAutoRecastCancelInput(SButton button)
        {
            if (button is SButton.ControllerStart or SButton.ControllerB or
                SButton.DPadUp or SButton.DPadDown or
                SButton.DPadLeft or SButton.DPadRight or
                SButton.LeftThumbstickUp or SButton.LeftThumbstickDown or
                SButton.LeftThumbstickLeft or SButton.LeftThumbstickRight)
            {
                return true;
            }

            if (!button.TryGetKeyboard(out var key)) return false;

            return Game1.options.doesInputListContain(Game1.options.menuButton, key) ||
                   Game1.options.doesInputListContain(Game1.options.moveUpButton, key) ||
                   Game1.options.doesInputListContain(Game1.options.moveDownButton, key) ||
                   Game1.options.doesInputListContain(Game1.options.moveLeftButton, key) ||
                   Game1.options.doesInputListContain(Game1.options.moveRightButton, key);
        }
    }

    // SMAPI invokes gameplay events for each local screen. Only settings and key bindings are shared.
    internal sealed class FishingSession
    {
        private const string WildBaitQualifiedItemId = "(O)774";
        private const string SonarBobberQualifiedItemId = "(O)SonarBobber";
        private const string MagicBaitQualifiedItemId = "(O)908";
        private const string CuriosityLureQualifiedItemId = "(O)856";
        private const string ChallengeBaitQualifiedItemId = "(O)ChallengeBait";
        private const string DeluxeBaitQualifiedItemId = "(O)DeluxeBait";
        private const int AutoAdvanceCatchRetryTicks = 30;
        private const int AutoAdvanceCatchMaxAttempts = 5;

        // The game's nominal tick rate. Used to turn a bobber's flight time into the number of
        // times FishingRod.tickUpdate can steer it, which is what bounds how far a real player
        // could have drifted the bobber sideways. This is an estimate, not an exact count: the
        // flight sprite ends on the first update where its accumulated real elapsed time passes
        // its interval, so uneven frame pacing changes how many steering ticks actually happen.
        // Only the sideways tolerance shifts as a result; where a cast lands is unaffected, and
        // the marker is computed from the same estimate so the two always agree on screen.
        private const float MillisecondsPerTick = 1000f / 60f;

        // Vanilla lets a cast drift sideways by this much per tick while the bobber is airborne:
        // 4px for a left/right cast, 2px for an up/down cast. See FishingRod.tickUpdate.
        private const float SidewaysDriftPerTickHorizontal = 4f;
        private const float SidewaysDriftPerTickVertical = 2f;

        // Shortest distance a cast can travel. The horizontal branch of the launch code subtracts
        // 8px from its clamped minimum; the vertical branch does not.
        private const float MinimumCastReachHorizontal = 120f;
        private const float MinimumCastReachVertical = 128f;

        private const int BubbleMarkerThickness = 4;
        private const int BubbleMarkerDashLength = 8;
        private const int BubbleMarkerDashCount = 5;

        private readonly ModEntry _mod;
        private ModConfig Config => _mod.Config;
        internal FishingRod AutoRecastRod => _autoRecastRod;

        internal FishingSession(ModEntry mod)
        {
            _mod = mod;
        }

        private BobberBar _minigame;
        private bool _catchCountResolved;
        private float _prevBobberPosition;
        private float _prevDistanceFromCatching;
        private float _prevTreasureCatchLevel;

        private FishingRod _swappedRod;
        private bool _baitSwapped;
        private StardewValley.Object _originalBait;
        private int _swappedTackleSlot = -1;
        private StardewValley.Object _originalTackle;

        private ItemGrabMenu _autoCollectDeferredMenu;
        private int _surplusFish;

        private (SButton Button, int Time, string Locale, SpriteFont Font, int Width) _hudKey;
        private string _hudText;
        private float _hudWidth;
        private FishingRod _autoRecastRod;
        private bool _autoRecastStopPending;
        private bool _autoRecastDispatched;
        private int _recastReadyTicks;
        private bool _autoRecastForcePower;
        private FishingRod _chargingRod;
        private int _autoAdvanceCatchAttempts;
        private int _autoAdvanceCatchCooldownTicks;

        private FishingRod _bubbleAssistRod;
        private Vector2 _bubbleAssistTarget;
        private Vector2 _bubbleAssistVisualCorrection;
        private Vector2 _bubbleAssistPinnedPosition;
        private float _bubbleAssistAppliedFraction;
        private bool _prevCastedInAir;
        private bool _castOwnedByAutoRecast;

        internal void OnMenuChanged(MenuChangedEventArgs args)
        {
            var player = Game1.player;
            if (player is not { IsLocalPlayer: true }) return;
            if (player.CurrentTool is not FishingRod rod) return;
            if (args.NewMenu is not BobberBar bar) return;
            if (!Config.Enabled) return;

            // Capture original bait id before RestoreSwap clears it, so we can replay the
            // BobberBar-constructor effects the synthetic Magic Bait swap suppressed.
            var swappedAwayBaitId = (_baitSwapped && _swappedRod == rod) ? _originalBait?.QualifiedItemId : null;

            // Normally restored on hit. Keep this fallback for a bar opened without a hit animation.
            RestoreSwap();

            // Replay constructor-time bait effects that the swap masked. Wild Bait reads from
            // rod.GetBait() at fade-out (post-restore) so it doesn't need replay; Specific Bait
            // targeting is a documented accepted trade-off when AlwaysMagicBait is enabled.
            if (swappedAwayBaitId == ChallengeBaitQualifiedItemId)
            {
                bar.challengeBaitFishes = 3;
            }
            else if (swappedAwayBaitId == DeluxeBaitQualifiedItemId)
            {
                bar.bobberBarHeight += 12;
                // BobberBar constructor sets bobberBarPos = 568 - bobberBarHeight; keep them coupled.
                bar.bobberBarPos = 568 - bar.bobberBarHeight;
            }

            if (Config.AlwaysSonarBobber && bar.bobbers != null &&
                !bar.bobbers.Contains(SonarBobberQualifiedItemId))
            {
                bar.bobbers.Add(SonarBobberQualifiedItemId);
            }

            if (Config.AlwaysMaxFishQuality)
            {
                bar.fishQuality = 4;
            }

            if (Config.AlwaysMaxFishSize)
            {
                // BobberBar constructor adds +1 to the rolled size, so a perfect maxFishSize roll yields maxFishSize+1.
                bar.fishSize = bar.maxFishSize + 1;
            }

            ApplyTreasureState(rod, bar);

            if (!Config.SkipMinigame)
            {
                SyncMinigame(bar);
            }
            else
            {
                var numCaught = GetDesiredFishCaughtCount(rod, bar, skip: true);

                if (Game1.isFestival())
                {
                    Game1.CurrentEvent.perfectFishing();
                }

                rod.pullFishFromWater(bar.whichFish, bar.fishSize, bar.fishQuality, (int)bar.difficulty, bar.treasure,
                    true, bar.fromFishPond, bar.setFlagOnCatch, bar.bossFish, numCaught);

                Game1.exitActiveMenu();
                Game1.setRichPresence("location", Game1.currentLocation.Name);
            }
        }

        internal void OnRenderedHud(RenderedHudEventArgs args)
        {
            if (_autoRecastRod == null || !Config.Enabled || _autoRecastStopPending ||
                Game1.activeClickableMenu != null || Game1.eventUp)
            {
                return;
            }

            var stopButton = _mod.Keys.StopAutoRecast;
            var stopTime = GetEffectiveStopTime(Config.StopAutoRecastAtTime);
            // The clock occupies much of the right side of a split-screen viewport.
            var width = Math.Max(1, (Game1.dayTimeMoneyBox?.xPositionOnScreen ?? Game1.uiViewport.Width) - 32);
            var key = (stopButton, stopTime, _mod.Helper.Translation.Locale, Game1.smallFont, width);
            if (_hudText == null || _hudKey != key)
            {
                _hudText = (stopButton, stopTime) switch
                {
                    (SButton.None, 0) => I18n.Message_AutoRecast_Hud_None(),
                    (SButton.None, _) => I18n.Message_AutoRecast_Hud_Time(Game1.getTimeOfDayString(stopTime)),
                    (_, 0) => I18n.Message_AutoRecast_Hud_Key(stopButton.ToString()),
                    _ => I18n.Message_AutoRecast_Hud_KeyTime(stopButton.ToString(), Game1.getTimeOfDayString(stopTime))
                };
                _hudWidth = Game1.smallFont.MeasureString(_hudText).X;
                if (_hudWidth > width)
                {
                    _hudText = Game1.parseText(_hudText, Game1.smallFont, width);
                    _hudWidth = Game1.smallFont.MeasureString(_hudText).X;
                }
                _hudKey = key;
            }

            var x = Math.Min((Game1.uiViewport.Width - _hudWidth) / 2f, width + 16f - _hudWidth);
            var y = 16;
            for (int i = 0; i < Game1.onScreenMenus.Count; i++)
            {
                // Toolbar.yPositionOnScreen is just below its last row when it moves to the top.
                if (Game1.onScreenMenus[i] is Toolbar toolbar && toolbar.yPositionOnScreen < Game1.uiViewport.Height / 2)
                    y = Math.Max(y, toolbar.yPositionOnScreen);
            }
            var position = new Vector2(Math.Max(16f, x), y);
            Utility.drawTextWithShadow(args.SpriteBatch, _hudText, Game1.smallFont, position, Game1.textColor);
        }

        internal void OnRenderedWorld(RenderedWorldEventArgs args)
        {
            if (!Config.Enabled || !Config.ShowFishingBubbleMarker || !Context.IsWorldReady) return;
            if (Game1.player is not { IsLocalPlayer: true } player) return;

            var location = player.currentLocation;
            var bubble = location?.fishSplashPoint.Value ?? Point.Zero;
            if (bubble == Point.Zero) return;
            if (!Utility.isOnScreen(bubble, 0, location)) return;

            // While the power bar is filling, answer "will this cast reach it?"; the rest of the
            // time, answer "could I reach it if I charged fully?".
            var rod = player.CurrentTool as FishingRod;
            var castingPower = rod is { isTimingCast: true } ? Math.Clamp(rod.castingPower, 0f, 1f) : 1f;
            PredictCastGeometry(player, castingPower, out var reach, out var flightMilliseconds);
            // Mirror the assist's own decline conditions so the marker is an honest preview: the
            // assist also refuses a bubble whose tile is not fishable (TryStartBubbleCastAssist),
            // and a live bubble is not guaranteed to sit on fishable water.
            var withinRange = location.canFishHere() &&
                              location.isTileFishable(bubble.X, bubble.Y) &&
                              IsBubbleWithinAssistRange(player, bubble, reach, flightMilliseconds);

            // RenderedWorld hands over a sprite batch with no viewport transform applied, so world
            // pixels have to be converted the same way the game converts its own world sprites.
            var topLeft = Game1.GlobalToLocal(Game1.viewport, new Vector2(bubble.X * 64, bubble.Y * 64));
            if (withinRange)
            {
                var elapsed = Game1.currentGameTime?.TotalGameTime.TotalMilliseconds ?? 0.0;
                var pulse = 0.55f + 0.45f * (float)Math.Sin(elapsed / 200.0);
                DrawBubbleMarker(args.SpriteBatch, topLeft, Color.LimeGreen * pulse, dashed: false);
            }
            else
            {
                DrawBubbleMarker(args.SpriteBatch, topLeft, Color.Gray * 0.6f, dashed: true);
            }
        }

        private static void DrawBubbleMarker(SpriteBatch spriteBatch, Vector2 topLeft, Color color,
            bool dashed)
        {
            const int size = 64;
            var x = (int)topLeft.X;
            var y = (int)topLeft.Y;

            if (!dashed)
            {
                spriteBatch.Draw(Game1.staminaRect, new Rectangle(x, y, size, BubbleMarkerThickness), color);
                spriteBatch.Draw(Game1.staminaRect,
                    new Rectangle(x, y + size - BubbleMarkerThickness, size, BubbleMarkerThickness), color);
                spriteBatch.Draw(Game1.staminaRect, new Rectangle(x, y, BubbleMarkerThickness, size), color);
                spriteBatch.Draw(Game1.staminaRect,
                    new Rectangle(x + size - BubbleMarkerThickness, y, BubbleMarkerThickness, size), color);
                return;
            }

            // Spaced so the first and last dash sit flush with the ends of each edge, otherwise
            // the far corners are left open and the frame reads as broken rather than dashed.
            var spacing = (size - BubbleMarkerDashLength) / (BubbleMarkerDashCount - 1);
            for (var i = 0; i < BubbleMarkerDashCount; i++)
            {
                var offset = i * spacing;
                spriteBatch.Draw(Game1.staminaRect,
                    new Rectangle(x + offset, y, BubbleMarkerDashLength, BubbleMarkerThickness), color);
                spriteBatch.Draw(Game1.staminaRect,
                    new Rectangle(x + offset, y + size - BubbleMarkerThickness, BubbleMarkerDashLength,
                        BubbleMarkerThickness), color);
                spriteBatch.Draw(Game1.staminaRect,
                    new Rectangle(x, y + offset, BubbleMarkerThickness, BubbleMarkerDashLength), color);
                spriteBatch.Draw(Game1.staminaRect,
                    new Rectangle(x + size - BubbleMarkerThickness, y + offset, BubbleMarkerThickness,
                        BubbleMarkerDashLength), color);
            }
        }

        internal void OnUpdateTicked()
        {
            var player = Game1.player;
            var rod = player is { IsLocalPlayer: true } ? player.CurrentTool as FishingRod : null;

            // inUse() falls to false in flight and can rise again on landing or when a fish
            // is held up. Only the start of a cast may arm the loop, even across a toggle.
            var wasCharging = _chargingRod;
            _chargingRod = rod != null && (rod.isTimingCast || rod.isCasting) ? rod : null;
            if (!Config.Enabled)
            {
                // Keep observing the cast so re-enabling cannot claim a cast already in progress.
                Disable();
                // Finish a catch that began while the mod was on.
                KeepSurplusFish(rod);
                if (rod == null || (!rod.inUse() && !rod.castedButBobberStillInAir)) _castOwnedByAutoRecast = false;
                if (Game1.activeClickableMenu != _autoCollectDeferredMenu) _autoCollectDeferredMenu = null;
                _prevCastedInAir = rod?.castedButBobberStillInAir ?? false;
                return;
            }

            UpdateSwapState(rod);
            UpdateAutoRecast(rod, _chargingRod != null && _chargingRod != wasCharging);
            // Runs after UpdateAutoRecast so _castOwnedByAutoRecast is already set for a cast the
            // loop dispatched on this same tick.
            UpdateBubbleCastAssist(player, rod);
            KeepSurplusFish(rod);
            UpdateFishingTreasureAutoCollect();

            if (rod != null)
            {
                // Retain the recovery for a live rod whose charge speed was already zero.
                if (rod.castingTimerSpeed == 0f) rod.castingTimerSpeed = 0.001f;
                if ((Config.AlwaysMaxCastPower || _autoRecastForcePower) && rod.isTimingCast)
                {
                    // Vanilla clamps at 1 and reverses the speed before checking for release.
                    // Keep the charge moving towards 1 so disabling mid-charge never strands it at zero.
                    rod.castingTimerSpeed = Math.Abs(rod.castingTimerSpeed);
                    rod.castingPower = 1f;
                }

                if (Config.BiteFaster && !rod.isNibbling && rod.isFishing && !rod.isReeling &&
                    !rod.pullingOutOfWater && !rod.hit)
                {
                    rod.timeUntilFishingBite = 0;
                }

                if (Config.HitAutomatically && rod.isNibbling && rod.isFishing && !rod.isReeling &&
                    !rod.pullingOutOfWater && !rod.hit)
                {
                    Farmer.useTool(player);
                }

                if (Game1.activeClickableMenu is BobberBar bar)
                {
                    UpdateMinigame(rod, bar);
                    return;
                }
            }
            _minigame = null;
        }

        private void SyncMinigame(BobberBar bar)
        {
            _minigame = bar;
            _catchCountResolved = false;
            _prevBobberPosition = bar.bobberPosition;
            _prevDistanceFromCatching = bar.distanceFromCatching;
            _prevTreasureCatchLevel = bar.treasureCatchLevel;
        }

        private void UpdateMinigame(FishingRod rod, BobberBar bar)
        {
            // Resync if the mod was enabled partway through a minigame.
            if (_minigame != bar) SyncMinigame(bar);

            if (Config.AlwaysMaxFishQuality) bar.fishQuality = 4;
            if (Config.AlwaysMaxFishSize) bar.fishSize = bar.maxFishSize + 1;

            if (bar.fadeOut)
            {
                // The game has committed to a win, loss or cancellation. Never scale that result.
                // Once the UI shrinks, BobberBar reads a positive challenge counter as its final
                // count. Use that override only for a successful double, before pullFishFromWater.
                if (!_catchCountResolved && bar.scale < 1f && bar.distanceFromCatching > 0.9f &&
                    bar.challengeBaitFishes < 0 && (Config.AlwaysCaughtDoubleFish || Config.CaughtDoubleFishOnAnyBait))
                {
                    _catchCountResolved = true;
                    if (GetDesiredFishCaughtCount(rod, bar, skip: false) == 2)
                        bar.challengeBaitFishes = 2;
                }
                return;
            }

            if (bar.fadeIn) return;

            if (Config.FishEasyCaught)
                bar.bobberPosition = bar.bobberBarPos + bar.bobberBarHeight / 2f - 25f;
            if (Config.TreasureEasyCaught)
                bar.treasurePosition = bar.bobberBarPos + bar.bobberBarHeight / 2f - 25f;

            bar.bobberPosition = ScaleChange(_prevBobberPosition, bar.bobberPosition,
                Config.FishMovementSpeedMultiplier, 532f);
            var multiplier = bar.distanceFromCatching < _prevDistanceFromCatching
                ? Config.ProgressBarDecreaseMultiplier : Config.ProgressBarIncreaseMultiplier;
            bar.distanceFromCatching = ScaleChange(_prevDistanceFromCatching, bar.distanceFromCatching, multiplier, 1f);
            if (!bar.treasureCaught)
                bar.treasureCatchLevel = ScaleChange(_prevTreasureCatchLevel, bar.treasureCatchLevel,
                    Config.TreasureCatchSpeedMultiplier, 1f);

            _prevBobberPosition = bar.bobberPosition;
            _prevDistanceFromCatching = bar.distanceFromCatching;
            _prevTreasureCatchLevel = bar.treasureCatchLevel;
        }

        private static float ScaleChange(float previous, float current, float multiplier, float maximum)
        {
            if (!float.IsFinite(multiplier) || multiplier < 0f) multiplier = 1f;
            return Math.Clamp(previous + (current - previous) * multiplier, 0f, maximum);
        }

        private void UpdateAutoRecast(FishingRod currentRod, bool startedCast)
        {
            if (_autoRecastRod == null && !startedCast) return;
            if (!Context.IsWorldReady || !Config.AutoRecast || currentRod == null || Game1.eventUp || Game1.currentMinigame != null)
            {
                ClearAutoRecast();
                return;
            }

            var player = Game1.player;
            var stopTime = GetEffectiveStopTime(Config.StopAutoRecastAtTime);
            var stopTimeReached = stopTime != 0 && Game1.timeOfDay >= stopTime;
            if (_autoRecastRod == null)
            {
                // Past the stop time the player can still fish by hand, but no loop starts.
                if (stopTimeReached) ShowAutoRecastNotice(I18n.Message_AutoRecast_Stopped_Time());
                else _autoRecastRod = currentRod;
                return;
            }

            var autoRecastRod = _autoRecastRod;
            if (currentRod != autoRecastRod)
            {
                ClearAutoRecast();
                return;
            }

            var rodInUse = currentRod.inUse();
            if (_autoRecastDispatched && rodInUse)
            {
                _autoRecastDispatched = false;
            }

            if (_autoRecastForcePower && !_autoRecastDispatched && !autoRecastRod.isTimingCast)
            {
                _autoRecastForcePower = false;
            }

            if (!autoRecastRod.fishCaught)
            {
                _autoAdvanceCatchAttempts = 0;
                _autoAdvanceCatchCooldownTicks = 0;
            }

            var readyToRecast = !_autoRecastDispatched && !rodInUse &&
                                !autoRecastRod.pullingOutOfWater && !autoRecastRod.showingTreasure &&
                                !autoRecastRod.castedButBobberStillInAir && !autoRecastRod.hit &&
                                Context.IsPlayerFree && !Game1.eventUp && !player.UsingTool &&
                                player.freezePause <= 0 && Game1.activeClickableMenu == null;

            if (readyToRecast && WouldNextCastExhaust(player, autoRecastRod))
            {
                ShowAutoRecastNotice(I18n.Message_AutoRecast_Stopped_Stamina());
                Game1.activeClickableMenu = new GameMenu();
                ClearAutoRecast();
                return;
            }

            if (stopTimeReached && !_autoRecastStopPending)
            {
                _autoRecastStopPending = true;
                ShowAutoRecastNotice(I18n.Message_AutoRecast_Stopped_Time());
            }

            // Advance the catch even while a stop is pending: the held-up fish keeps the rod busy, so
            // without this a stop that lands mid-catch would wait for a click that an unattended
            // player never makes, and the game menu that protects them from the 2:00 AM pass-out
            // would never open. Advancing cannot start a cast, so a pending stop still wins.
            if (autoRecastRod.fishCaught && Game1.activeClickableMenu == null &&
                !Game1.eventUp && player.freezePause <= 0)
            {
                if (_autoAdvanceCatchCooldownTicks > 0)
                {
                    _autoAdvanceCatchCooldownTicks--;
                    return;
                }

                autoRecastRod.doneHoldingFish(player);
                _autoAdvanceCatchAttempts++;

                if (autoRecastRod.fishCaught && _autoAdvanceCatchAttempts >= AutoAdvanceCatchMaxAttempts)
                {
                    ShowAutoRecastNotice(I18n.Message_AutoRecast_Stopped_Manual());
                    ClearAutoRecast();
                    return;
                }

                // Secret-note catches can return without changing fishCaught, so retry slowly and give up.
                _autoAdvanceCatchCooldownTicks = AutoAdvanceCatchRetryTicks;
                return;
            }

            if (_autoRecastStopPending)
            {
                if (readyToRecast)
                {
                    Game1.activeClickableMenu = new GameMenu();
                    ClearAutoRecast();
                }
                else if (autoRecastRod.isFishing && !autoRecastRod.isNibbling && !autoRecastRod.isReeling &&
                         !autoRecastRod.pullingOutOfWater && !autoRecastRod.hit)
                {
                    // The wait for a bite can outlast the time left before the 2:00 AM pass-out.
                    // Reel the empty line in, so that the menu opens once the rod is idle.
                    Farmer.useTool(player);
                }
                return;
            }

            if (!readyToRecast)
            {
                _recastReadyTicks = 0;
                return;
            }

            // Peers poll startCasting before doneFishing. Give the previous catch a
            // separate farmer update and time to play out before starting the next cast.
            if (Context.IsMultiplayer && _recastReadyTicks <
                Game1.Multiplayer.farmerDeltaBroadcastPeriod + Game1.Multiplayer.interpolationTicks())
            {
                _recastReadyTicks++;
                return;
            }
            _recastReadyTicks = 0;

            if (!IsFullPowerCastFishable(player))
            {
                // A full-power recast from here would land off fishable water. Stop rather than wait:
                // repositioning needs a movement input, and movement is itself a cancel input, so an
                // armed loop that waits here can never recover and the overlay would lie indefinitely.
                ShowAutoRecastNotice(I18n.Message_AutoRecast_Stopped_NoWater());
                ClearAutoRecast();
                return;
            }

            player.BeginUsingTool();
            _chargingRod = autoRecastRod;
            _autoRecastDispatched = true;
            _autoRecastForcePower = true;
            // Marks this cast as loop-initiated for the whole of its life. The two flags above
            // cannot serve that purpose: both are already cleared by the time the bobber leaves
            // the rod, which is the moment the bubble assist decides whether to engage.
            _castOwnedByAutoRecast = true;
        }

        private void UpdateBubbleCastAssist(Farmer player, FishingRod rod)
        {
            if (rod == null || !Context.IsWorldReady)
            {
                if (_prevCastedInAir || _castOwnedByAutoRecast) ResetBubbleCastAssist();
                return;
            }

            var bobberInAir = rod.castedButBobberStillInAir;
            var bobberWasInAir = _prevCastedInAir;
            _prevCastedInAir = bobberInAir;

            if (!bobberInAir)
            {
                // Stop writing the moment the bobber lands. From here the game animates bobber.Y
                // itself every tick, and holding it at a fixed point would freeze that bob.
                if (_bubbleAssistRod != null) ClearBubbleCastAssist();
                if (_castOwnedByAutoRecast && (bobberWasInAir || !rod.inUse()))
                {
                    _castOwnedByAutoRecast = false;
                }

                return;
            }

            if (_bubbleAssistRod == null)
            {
                // Decide once, on the tick the bobber leaves the rod. A later tick would be
                // reading a launch point the game has already nudged sideways.
                if (bobberWasInAir || !Config.CastAtFishingBubbles || _castOwnedByAutoRecast) return;
                if (!TryStartBubbleCastAssist(player, rod)) return;
            }
            else if (_bubbleAssistRod != rod || !Config.CastAtFishingBubbles)
            {
                ClearBubbleCastAssist();
                return;
            }

            // SMAPI raises UpdateTicked after the game has updated, so this absolute write lands
            // on top of whatever sideways nudge the game applied this tick.
            var nudgeThisTick = rod.bobber.Value - _bubbleAssistPinnedPosition;
            rod.bobber.Set(_bubbleAssistTarget);
            _bubbleAssistPinnedPosition = _bubbleAssistTarget;

            if (rod.animations.Count > 0)
            {
                var sprite = rod.animations[0];
                if (sprite.interval > 0f)
                {
                    // Spread the correction across the flight instead of snapping the bobber
                    // sprite, so the throw still reads as one arc. Run one tick ahead of the
                    // sprite's own clock: the tick that ends the flight removes the sprite and
                    // lands the cast inside the game's update, before this code runs again, so a
                    // correction that only finished at the true end would never finish at all and
                    // the bobber would jump the last of the distance on landing.
                    var progress = Math.Clamp(
                        (sprite.timer + MillisecondsPerTick) / sprite.interval, 0f, 1f);
                    var step = _bubbleAssistVisualCorrection *
                               (progress - _bubbleAssistAppliedFraction);

                    // The game moves the sprite by the same nudge it just gave the bobber. The
                    // bobber is pinned, so take that movement back off the sprite as well; a
                    // player leaning on a movement key would otherwise watch the bobber drift
                    // away from the point the cast actually lands on.
                    sprite.position += step - nudgeThisTick;
                    _bubbleAssistAppliedFraction = progress;
                }
            }
        }

        private bool TryStartBubbleCastAssist(Farmer player, FishingRod rod)
        {
            var location = player.currentLocation;
            if (location == null) return false;

            var bubble = location.fishSplashPoint.Value;
            if (bubble == Point.Zero) return false;
            if (!Utility.isOnScreen(bubble, 0, location)) return false;

            // A bubble is not guaranteed to sit on fishable water: the spawn test allows tiles
            // that isTileFishable rejects. Casting at one would spend stamina for nothing and
            // wake the game's own "nudge onto water" correction.
            if (!location.canFishHere() || !location.isTileFishable(bubble.X, bubble.Y)) return false;

            if (rod.animations.Count == 0) return false;
            var flightMilliseconds = rod.animations[0].interval;
            if (flightMilliseconds <= 0f) return false;

            // The reach of this particular cast, taken from the point the game just threw at.
            // Only the component along the cast direction is read: every sideways nudge the game
            // applies is perpendicular to it, so this stays exact even after one tick of drift.
            var standingPixel = player.StandingPixel;
            var launch = rod.bobber.Value;
            var reach = player.FacingDirection switch
            {
                1 => launch.X - standingPixel.X,
                3 => standingPixel.X - launch.X,
                2 => launch.Y - standingPixel.Y,
                _ => standingPixel.Y - launch.Y
            };

            if (!IsBubbleWithinAssistRange(player, bubble, reach, flightMilliseconds)) return false;

            _bubbleAssistRod = rod;
            _bubbleAssistTarget = GetBubbleTileCenter(bubble);
            _bubbleAssistVisualCorrection = _bubbleAssistTarget - launch;
            _bubbleAssistPinnedPosition = launch;
            _bubbleAssistAppliedFraction = 0f;
            return true;
        }

        /// <summary>Aims at the middle of the bubble tile, which is the one point that satisfies
        /// all three of the game's bubble rewards at once: the faster bite, the deeper-water fish
        /// roll, and the fish frenzy's guaranteed species.</summary>
        private static Vector2 GetBubbleTileCenter(Point bubble)
        {
            return new Vector2(bubble.X * 64 + 32, bubble.Y * 64 + 32);
        }

        private bool IsBubbleWithinAssistRange(Farmer player, Point bubble, float reach,
            float flightMilliseconds)
        {
            if (reach <= 0f || flightMilliseconds <= 0f) return false;

            var standingPixel = player.StandingPixel;
            var target = GetBubbleTileCenter(bubble);
            var castsSideways = player.FacingDirection == 1 || player.FacingDirection == 3;

            float distanceAhead;
            float distanceAcross;
            if (castsSideways)
            {
                distanceAhead = player.FacingDirection == 1
                    ? target.X - standingPixel.X
                    : standingPixel.X - target.X;
                distanceAcross = Math.Abs(target.Y - standingPixel.Y);
            }
            else
            {
                distanceAhead = player.FacingDirection == 2
                    ? target.Y - standingPixel.Y
                    : standingPixel.Y - target.Y;
                distanceAcross = Math.Abs(target.X - standingPixel.X);
            }

            if (Config.WidenBubbleCastAssist)
            {
                // Widening lifts the sideways limit only. The distance test still uses this
                // cast's own reach, so the bobber never travels further than it would have.
                return distanceAhead >= distanceAcross &&
                       Vector2.Distance(new Vector2(standingPixel.X, standingPixel.Y), target) <= reach;
            }

            // Only what the player could have hit by hand: a distance the cast can be charged to,
            // and a sideways offset no larger than the drift they could have steered in flight.
            var minimumReach = castsSideways ? MinimumCastReachHorizontal : MinimumCastReachVertical;
            if (distanceAhead < minimumReach || distanceAhead > reach) return false;

            var driftPerTick = castsSideways
                ? SidewaysDriftPerTickHorizontal
                : SidewaysDriftPerTickVertical;
            return distanceAcross <= driftPerTick * (flightMilliseconds / MillisecondsPerTick);
        }

        /// <summary>Reproduces the reach and flight time the game computes when a bobber is
        /// thrown. The marker needs these before a cast exists; the assist itself reads the real
        /// values off the cast in flight instead.</summary>
        private static void PredictCastGeometry(Farmer player, float castingPower, out float reach,
            out float flightMilliseconds)
        {
            var addedDistance = player.FishingLevel >= 15 ? 4 :
                player.FishingLevel >= 8 ? 3 :
                player.FishingLevel >= 4 ? 2 :
                player.FishingLevel >= 1 ? 1 : 0;
            const float gravity = 0.005f;

            if (player.FacingDirection == 1 || player.FacingDirection == 3)
            {
                reach = Math.Max(128f, castingPower * (addedDistance + 4) * 64f) - 8f;
                var launchSpeed = (float)(reach * Math.Sqrt(gravity / (2f * (reach + 96f))));
                flightMilliseconds = 2f * (launchSpeed / gravity) +
                                     (float)((Math.Sqrt(launchSpeed * launchSpeed + 2f * gravity * 96f) -
                                              launchSpeed) / gravity);
                return;
            }

            reach = Math.Max(128f, castingPower * (addedDistance + 3) * 64f);
            var offset = 0f - reach;
            var arcHeight = Math.Abs(offset - 64f);
            if (player.FacingDirection == 0)
            {
                offset = 0f - offset;
                arcHeight += 64f;
            }

            var verticalSpeed = (float)Math.Sqrt(2f * gravity * arcHeight);
            flightMilliseconds =
                (float)(Math.Sqrt(2f * (arcHeight - offset) / gravity) + verticalSpeed / gravity) * 1.05f;
            if (player.FacingDirection == 0) flightMilliseconds *= 1.05f;
        }

        private void ClearBubbleCastAssist()
        {
            _bubbleAssistRod = null;
            _bubbleAssistTarget = Vector2.Zero;
            _bubbleAssistVisualCorrection = Vector2.Zero;
            _bubbleAssistPinnedPosition = Vector2.Zero;
            _bubbleAssistAppliedFraction = 0f;
        }

        private void ResetBubbleCastAssist()
        {
            ClearBubbleCastAssist();
            _prevCastedInAir = false;
            _castOwnedByAutoRecast = false;
        }

        // The upper bound is 1:50 AM (2550), not the game's 2:00 AM end-of-day (2600). At 2600 the
        // vanilla Game1.UpdateOther pass-out check (timeOfDay >= 2600) runs inside the game update,
        // before SMAPI raises UpdateTicked where this loop opens its stop menu, so a 2600 threshold
        // could pass the player out before the clock-freezing menu ever opens. Stopping one step
        // earlier leaves time to reel in an empty line. A fish that is already hooked is finished
        // first, so a long minigame can still run past 2:00 AM.
        private static bool IsValidStopTime(int time)
        {
            return time >= 600 && time <= 2550 && time % 10 == 0 && time % 100 <= 50;
        }

        internal static int GetEffectiveStopTime(int time)
        {
            // Preserve configs written by the initial implementation: 2600 was previously accepted,
            // but waiting until then loses the race with the game's 2:00 AM pass-out check.
            if (time == 2600) return 2550;
            return IsValidStopTime(time) ? time : 0;
        }

        private static bool WouldNextCastExhaust(Farmer player, FishingRod rod)
        {
            // beginUsing rejects even free casts at or below one stamina. Above that threshold
            // skip the cost check when the rod is Efficient or stamina loss is suppressed.
            if (player.Stamina <= 1f) return true;
            if (rod.hasEnchantmentOfType<EfficientToolEnchantment>()) return false;
            if (player.hasBuff("statue_of_blessings_2")) return false;

            return player.Stamina - (8f - player.FishingLevel * 0.1f) <= 0f;
        }

        private static bool IsFullPowerCastFishable(Farmer player)
        {
            var addedDistance = player.FishingLevel >= 15 ? 4 :
                player.FishingLevel >= 8 ? 3 :
                player.FishingLevel >= 4 ? 2 :
                player.FishingLevel >= 1 ? 1 : 0;
            var standingPixel = player.StandingPixel;
            float bobberX;
            float bobberY;

            if (player.FacingDirection == 1 || player.FacingDirection == 3)
            {
                var distance = Math.Max(128f, 1f * (addedDistance + 4) * 64f);
                distance -= 8f;
                bobberX = standingPixel.X + (player.FacingDirection != 3 ? 1 : -1) * distance;
                bobberY = standingPixel.Y;
            }
            else
            {
                var distance = 0f - Math.Max(128f, 1f * (addedDistance + 3) * 64f);
                if (player.FacingDirection == 0) distance = 0f - distance;
                bobberX = standingPixel.X;
                bobberY = standingPixel.Y - distance;
            }

            var tileX = (int)(bobberX / 64f);
            var tileY = (int)(bobberY / 64f);
            return player.currentLocation.canFishHere() &&
                   player.currentLocation.isTileFishable(tileX, tileY);
        }

        private static void ShowAutoRecastNotice(string text)
        {
            Game1.addHUDMessage(new HUDMessage(text, HUDMessage.error_type)
            {
                noIcon = true,
                timeLeft = HUDMessage.defaultTime
            });
        }

        // When a catch with treasure does not fit in the inventory, the game adds the fish to the
        // treasure menu only if exactly one is left over. Two or more would be lost, which the
        // double-fish and treasure options turn from a rare event into a regular one.
        private void KeepSurplusFish(FishingRod rod)
        {
            if (rod is { showingTreasure: true })
            {
                if (!Config.Enabled) return;

                // Only the treasure and derby tag animations carry a leftover count here.
                foreach (var animation in rod.animations)
                {
                    if (animation.extraInfoForEndBehavior <= 0) continue;
                    _surplusFish = Math.Max(_surplusFish, animation.extraInfoForEndBehavior);
                    animation.extraInfoForEndBehavior = 1;
                }
                return;
            }

            // The menu opens in the same update that ends showingTreasure, so the count never
            // outlives its own catch.
            if (_surplusFish > 0 && rod?.whichFish != null &&
                Game1.activeClickableMenu is ItemGrabMenu menu && menu.context == rod)
            {
                var items = menu.ItemsToGrabMenu.actualInventory;
                var fish = items.FirstOrDefault(item => item?.QualifiedItemId == rod.whichFish.QualifiedItemId);
                if (fish == null)
                {
                    // The Desert Festival's Golden Bobber clears the chest, fish included.
                    fish = rod.whichFish.CreateItemOrErrorItem(1, rod.fishQuality);
                    fish.SetFlagOnPickup = rod.setFlagOnCatch;
                    items.Add(fish);
                }
                fish.Stack = _surplusFish;
            }
            _surplusFish = 0;
        }

        private void UpdateFishingTreasureAutoCollect()
        {
            if (Game1.activeClickableMenu is not ItemGrabMenu grab || grab.context is not FishingRod ||
                !Context.IsWorldReady || Game1.player is not { IsLocalPlayer: true })
            {
                // The fishing menu is gone, so a menu handed back earlier can be forgotten.
                _autoCollectDeferredMenu = null;
                return;
            }

            if (!Config.AutoCollectFishingTreasure) return;

            // Once a menu is handed back to the player it stays theirs until they close it. Game1's
            // exitActiveMenu just nulls activeClickableMenu without running cleanupBeforeExit or the
            // held-item exit behavior, so closing it under a picked-up item would destroy that item,
            // and it would also let an active auto-recast loop start its next cast too early.
            if (ReferenceEquals(_autoCollectDeferredMenu, grab) || grab.heldItem != null)
            {
                _autoCollectDeferredMenu = grab;
                return;
            }

            var inventory = grab.ItemsToGrabMenu.actualInventory;
            var hasRemainingItems = false;
            for (var index = 0; index < inventory.Count; index++)
            {
                var item = inventory[index];
                if (item == null) continue;

                if (Game1.player.addItemToInventory(item) == null)
                {
                    inventory[index] = null;
                }
                else
                {
                    hasRemainingItems = true;
                }
            }

            if (hasRemainingItems)
            {
                _autoCollectDeferredMenu = grab;
                return;
            }

            Game1.exitActiveMenu();
            _autoCollectDeferredMenu = null;
        }

        private void ClearAutoRecast()
        {
            _autoRecastRod = null;
            _hudText = null;
            _autoRecastStopPending = false;
            _autoRecastDispatched = false;
            _recastReadyTicks = 0;
            _autoRecastForcePower = false;
            _autoAdvanceCatchAttempts = 0;
            _autoAdvanceCatchCooldownTicks = 0;
            // Keep _chargingRod so cancellation during charging lasts for the whole cast.
        }

        private void ApplyTreasureState(FishingRod rod, BobberBar bar)
        {
            var hadTreasureBeforeMod = bar.treasure;
            if (Config.TreasureAlwaysBeFound)
            {
                bar.treasure = true;
            }

            if (Config.AlwaysGoldenTreasure && bar.treasure)
            {
                bar.goldenTreasure = true;
            }
            else if (!hadTreasureBeforeMod && bar.treasure)
            {
                // This mirrors FishingRod.startMinigameEndFunction in 1.6.15 for post-added treasure only.
                bar.goldenTreasure = ShouldForceGoldenTreasure();
            }

            rod.goldenTreasure = bar.goldenTreasure;
        }

        private int GetDesiredFishCaughtCount(FishingRod rod, BobberBar bar, bool skip)
        {
            if (rod.bossFish || bar.bossFish)
            {
                return 1;
            }

            // In 1.6, Challenge Bait can override the usual double-fish result with its remaining fish count.
            if (bar.challengeBaitFishes > 0)
            {
                return bar.challengeBaitFishes;
            }

            var wild = rod.GetBait()?.QualifiedItemId == WildBaitQualifiedItemId;
            if (!wild && !Config.CaughtDoubleFishOnAnyBait) return 1;
            if (Config.AlwaysCaughtDoubleFish) return 2;

            // During a played minigame vanilla rolls Wild Bait at the end of fade-out.
            if (wild && !skip) return 1;
            return Game1.random.NextDouble() < 0.25 + Game1.player.DailyLuck / 2.0 ? 2 : 1;
        }

        private bool ShouldForceGoldenTreasure()
        {
            if (Game1.player.stats.Get(StatKeys.Mastery(1)) == 0)
            {
                return false;
            }

            return Game1.random.NextDouble() < 0.25 + Game1.player.team.AverageDailyLuck();
        }

        private void UpdateSwapState(FishingRod rod)
        {
            // hit is set after getFish, while the hit animation is still playing. Restore
            // before the game reads Magnet, Treasure Hunter and the other tackle for the bar.
            if (_swappedRod != null && (_swappedRod != rod || !_swappedRod.isFishing || _swappedRod.hit ||
                Context.IsMultiplayer || (_baitSwapped && !Config.AlwaysMagicBait) ||
                (_swappedTackleSlot >= 0 && !Config.AlwaysCuriosityLure)))
            {
                RestoreSwap();
            }

            if (rod == null || !rod.isFishing || rod.isReeling || rod.pullingOutOfWater || rod.hit) return;

            TrySwapBait(rod);
            TrySwapTackle(rod);
        }

        private void TrySwapBait(FishingRod rod)
        {
            if (!Config.AlwaysMagicBait || _baitSwapped) return;
            // FishingRod.attachments is a NetObjectArray; mutating it in multiplayer can propagate
            // the synthetic to the host and persist on disconnect/remote save. Disable the swap
            // outside single-player until a host-coordinated restore protocol is in place.
            if (Context.IsMultiplayer) return;
            if (!rod.CanUseBait()) return;
            if (rod.attachments.Count <= 0) return;

            var current = rod.attachments[0];
            // Mirror the tackle swap: insert a temporary Magic Bait even when no bait is equipped.
            // The original (null included) is restored before any consumption, so nothing is gifted.
            if (current?.QualifiedItemId == MagicBaitQualifiedItemId) return;

            var substitute = ItemRegistry.Create(MagicBaitQualifiedItemId) as StardewValley.Object;
            if (substitute == null) return;

            _originalBait = current;
            rod.attachments[0] = substitute;
            _baitSwapped = true;
            _swappedRod = rod;
        }

        private void TrySwapTackle(FishingRod rod)
        {
            if (!Config.AlwaysCuriosityLure) return;
            // See TrySwapBait: disable the tackle swap in multiplayer for the same net-field reason.
            if (Context.IsMultiplayer) return;
            if (!rod.CanUseTackle()) return;
            if (_swappedTackleSlot >= 0) return;

            var attachments = rod.attachments;
            var slotCount = attachments.Count;
            if (slotCount < 2) return;

            // If any tackle slot already holds a Curiosity Lure, leave it alone.
            for (var i = 1; i < slotCount; i++)
            {
                if (attachments[i]?.QualifiedItemId == CuriosityLureQualifiedItemId) return;
            }

            // Prefer an empty tackle slot so the player's existing tackle effect is preserved.
            var slot = -1;
            for (var i = 1; i < slotCount; i++)
            {
                if (attachments[i] == null)
                {
                    slot = i;
                    break;
                }
            }
            if (slot < 0) slot = 1;

            var substitute = ItemRegistry.Create(CuriosityLureQualifiedItemId) as StardewValley.Object;
            if (substitute == null) return;

            _originalTackle = attachments[slot];
            attachments[slot] = substitute;
            _swappedTackleSlot = slot;
            _swappedRod = rod;
        }

        internal void RestoreSwap()
        {
            var rod = _swappedRod;
            if (rod == null) return;

            if (_baitSwapped && rod.attachments.Count > 0)
            {
                rod.attachments[0] = _originalBait;
            }

            if (_swappedTackleSlot >= 0 && rod.attachments.Count > _swappedTackleSlot)
            {
                rod.attachments[_swappedTackleSlot] = _originalTackle;
            }

            ClearSwapState();
        }

        private void ClearSwapState()
        {
            _swappedRod = null;
            _baitSwapped = false;
            _originalBait = null;
            _swappedTackleSlot = -1;
            _originalTackle = null;
        }

        internal void CancelAutoRecast()
        {
            if (_autoRecastRod == null) return;
            ClearAutoRecast();
            ShowAutoRecastNotice(I18n.Message_AutoRecast_Stopped_Manual());
        }

        internal void Disable()
        {
            if (_swappedRod != null) RestoreSwap();
            if (_autoRecastRod != null) ClearAutoRecast();
            if (_bubbleAssistRod != null) ClearBubbleCastAssist();
            _minigame = null;
        }

        internal void Reset()
        {
            Disable();
            ResetBubbleCastAssist();
            _autoCollectDeferredMenu = null;
            _surplusFish = 0;
            _chargingRod = null;
        }
    }
}
