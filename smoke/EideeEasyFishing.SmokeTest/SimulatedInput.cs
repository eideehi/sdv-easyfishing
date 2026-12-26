using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using StardewModdingAPI;
using StardewValley;
using StardewValley.Tools;
using StardewValley.Util;

namespace EideeEasyFishing.SmokeTest
{
    /// <summary>The outcome of a bounded condition wait.</summary>
    internal sealed class WaitResult
    {
        public bool Met { get; set; }
        public long ElapsedMs { get; set; }

        /// <summary>The last exception the condition threw while it was polled, or null.</summary>
        public string LastError { get; set; }

        public string Describe(string what, int timeoutMs)
        {
            return Met
                ? $"{what} after {ElapsedMs}ms"
                : $"timed out after {timeoutMs}ms waiting for {what}{(LastError == null ? "" : $" (last condition error: {LastError})")}";
        }
    }

    /// <summary>Bounded condition waits for check bodies. Each wait ends as soon as its condition holds.</summary>
    internal static class Wait
    {
        /// <summary>Yields one update tick at a time until the condition holds or the timeout passes.</summary>
        public static IEnumerable<object> Until(Func<bool> condition, int timeoutMs, WaitResult result)
        {
            result.Met = false;
            result.LastError = null;
            var timer = Stopwatch.StartNew();
            while (true)
            {
                bool met = false;
                try
                {
                    met = condition();
                }
                catch (Exception ex)
                {
                    result.LastError = $"{ex.GetType().Name}: {ex.Message}";
                }

                if (met || timer.ElapsedMilliseconds >= timeoutMs)
                {
                    result.Met = met;
                    result.ElapsedMs = timer.ElapsedMilliseconds;
                    yield break;
                }
                yield return null;
            }
        }
    }

    /// <summary>
    /// Presses the use-tool button once, or holds and releases the move-right direction, through
    /// the game's own input simulator hook. The game reads this hook only inside its world control
    /// update, which also runs while the window is inactive as long as a simulator is set.
    /// </summary>
    internal sealed class SmokeInputSimulator : IInputSimulator
    {
        public bool PressUseTool { get; set; }

        /// <summary>Holds the move-right direction on every update the player can move while set.</summary>
        public bool HoldMoveRight { get; set; }

        /// <summary>Releases the move-right direction on the next update.</summary>
        public bool ReleaseMoveRight { get; set; }

        public void SimulateInput(ref bool actionButtonPressed, ref bool switchToolButtonPressed, ref bool useToolButtonPressed, ref bool useToolButtonReleased, ref bool addItemToInventoryButtonPressed, ref bool cancelButtonPressed, ref bool moveUpPressed, ref bool moveRightPressed, ref bool moveLeftPressed, ref bool moveDownPressed, ref bool moveUpReleased, ref bool moveRightReleased, ref bool moveLeftReleased, ref bool moveDownReleased, ref bool moveUpHeld, ref bool moveRightHeld, ref bool moveLeftHeld, ref bool moveDownHeld)
        {
            if (PressUseTool)
            {
                useToolButtonPressed = true;
                PressUseTool = false;
            }
            if (HoldMoveRight)
            {
                // A direction held while the player cannot move (during a cast) builds up the
                // game's repeat counter, which then takes the place of walking; so the direction
                // is held only while the player can move and released otherwise.
                if (Game1.player?.CanMove == true) moveRightHeld = true;
                else moveRightReleased = true;
            }
            if (ReleaseMoveRight)
            {
                moveRightReleased = true;
                ReleaseMoveRight = false;
            }
        }
    }

    /// <summary>
    /// Owns every simulated input of a run: buttons held through SMAPI, the game's input
    /// simulator hook, and a manual-cast marker. The runner releases all of it after every check.
    /// </summary>
    internal sealed class InputDriver
    {
        private const string InputSimulatorFieldName = "inputSimulator";

        private readonly IModHelper _helper;
        private readonly HashSet<SButton> _held = new();
        public bool ManualCastPending { get; private set; }

        public InputDriver(IModHelper helper)
        {
            _helper = helper;
        }

        /// <summary>Whether any simulated input is in effect: a held button, the simulator hook, or a manual cast in progress.</summary>
        public bool Active => ManualCastPending || _held.Count > 0 || SimulatorSet();

        /// <summary>Holds a button down for this update tick; call again each tick to keep it down.</summary>
        public void Hold(SButton button)
        {
            _helper.Input.Press(button);
            _held.Add(button);
        }

        /// <summary>Releases a held button.</summary>
        public void Release(SButton button)
        {
            _helper.Input.Suppress(button);
            _held.Remove(button);
        }

        /// <summary>Marks the start or end of a simulated manual cast, so the casts it starts count as manual.</summary>
        public void SetManual(bool manual)
        {
            ManualCastPending = manual;
        }

        /// <summary>Sets or clears <c>Game1.inputSimulator</c>, a protected internal static field.</summary>
        public static void SetSimulator(IInputSimulator simulator)
        {
            SimulatorField().SetValue(null, simulator);
        }

        /// <summary>The current value of <c>Game1.inputSimulator</c>.</summary>
        public static IInputSimulator CurrentSimulator()
        {
            return (IInputSimulator)SimulatorField().GetValue(null);
        }

        /// <summary>
        /// Releases every held button, clears the input simulator hook and the manual marker, and
        /// reports what it released.
        /// </summary>
        public void ReleaseAll(List<string> done, List<string> problems)
        {
            foreach (SButton button in _held.ToList())
            {
                Release(button);
                done.Add($"released {button}");
            }
            if (ManualCastPending)
            {
                ManualCastPending = false;
                done.Add("ended the manual cast");
            }
            try
            {
                if (CurrentSimulator() != null)
                {
                    SetSimulator(null);
                    done.Add("cleared the input simulator");
                }
                if (CurrentSimulator() != null)
                {
                    problems.Add("the input simulator is still set after clearing it");
                }
            }
            catch (Exception ex)
            {
                problems.Add($"the input simulator could not be cleared: {ex.GetType().Name}: {ex.Message}");
            }
        }

        // Never throws: it is also read from inside the game's own cast code.
        private static bool SimulatorSet()
        {
            try
            {
                return CurrentSimulator() != null;
            }
            catch
            {
                return false;
            }
        }

        private static FieldInfo SimulatorField()
        {
            return typeof(Game1).GetField(InputSimulatorFieldName, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                ?? throw new MissingFieldException($"missing member StardewValley.Game1.{InputSimulatorFieldName}");
        }

        /// <summary>
        /// Finds a keyboard key bound to the use-tool action. The minigame key handler takes a
        /// keyboard key, and a held keyboard key keeps a cast charging.
        /// </summary>
        public static bool TryGetUseToolKey(out Keys key, out SButton button, out string error)
        {
            key = Keys.None;
            button = SButton.None;
            error = null;
            InputButton[] bindings = Game1.options?.useToolButton;
            if (bindings == null)
            {
                error = "Game1.options.useToolButton is not available";
                return false;
            }

            InputButton binding = bindings.FirstOrDefault(candidate => candidate.key != Keys.None);
            if (binding.key == Keys.None)
            {
                error = $"no keyboard key is bound to use tool (bindings: {string.Join(",", bindings.Select(candidate => candidate.ToSButton()))})";
                return false;
            }
            key = binding.key;
            button = binding.ToSButton();
            return true;
        }
    }

    /// <summary>How a simulated manual cast starts.</summary>
    internal enum CastRoute
    {
        /// <summary>
        /// The game's input path, for casts in the world and in the ice contest: the input
        /// simulator presses the use-tool button and a held SMAPI button press keeps it down
        /// while the cast charges.
        /// </summary>
        GameInput,

        /// <summary>
        /// For the Fair's fishing minigame, which never reads the input simulator and polls keys
        /// only while its window is active: the minigame's own key handler is called with the
        /// use-tool key, the call the game makes for a real key press, and a held SMAPI button
        /// press keeps the key down while the cast charges.
        /// </summary>
        MinigameKeyHandler
    }

    /// <summary>What one simulated manual cast did.</summary>
    internal sealed class CastObservation
    {
        public string Outcome { get; set; } = "not started";
        public bool Landed { get; set; }
        public string Button { get; set; } = "none";
        public bool MinimizedThroughout { get; set; } = true;
        public bool SawTimingCast { get; set; }
        public float TargetPower { get; set; }
        public float PowerAtReleaseRequest { get; set; } = -1f;
        public float PowerFirstInAir { get; set; } = -1f;
        public bool LandedOffWater { get; set; }
        public Point BobberTile { get; set; }
        public bool BobberTileFishable { get; set; }
        public Point PlayerTile { get; set; }
        public int Facing { get; set; } = -1;
        public long TotalMs { get; set; }

        /// <summary>Whether the game read the input simulator's one-shot press; null when no simulator was used.</summary>
        public bool? SimulatorPressRead { get; set; }

        /// <summary>The input and rod state when the cast did not proceed; empty when nothing went wrong.</summary>
        public string FailureDetail { get; set; } = "";

        public string Describe()
        {
            return $"outcome={Outcome} landed={Landed} minimizedThroughout={MinimizedThroughout} button={Button} timingCast={SawTimingCast} " +
                $"targetPower={TargetPower:F3} powerAtReleaseRequest={PowerAtReleaseRequest:F3} powerFirstInAir={PowerFirstInAir:F3} " +
                $"bobberTile=({BobberTile.X},{BobberTile.Y}) fishable={BobberTileFishable} player=({PlayerTile.X},{PlayerTile.Y}) facing={Facing} " +
                $"totalMs={TotalMs} simulatorPressRead={SimulatorPressRead?.ToString() ?? "n/a"}{(FailureDetail.Length == 0 ? "" : $" failureDetail=({FailureDetail})")}";
        }
    }

    /// <summary>Simulated manual casting with the window minimized.</summary>
    internal static class ManualCasting
    {
        private const int StartTimeoutMs = 3000;
        private const int FlightTimeoutMs = 10000;

        /// <summary>
        /// Hides the cursor for this frame, so the game aims a cast by the farmer's facing
        /// direction instead of wherever the real mouse happens to be.
        /// </summary>
        private static void HideCursor()
        {
            Game1.mouseCursorTransparency = 0f;
            Game1.wasMouseVisibleThisFrame = false;
        }

        /// <summary>The input and rod state that decides whether a cast starts or keeps charging.</summary>
        private static string DescribeInputState(IModHelper helper, FishingRod rod, Keys key, SButton button)
        {
            return $"heldBySmapi={helper.Input.IsDown(button)} downInGameKeyboardState={Game1.GetKeyboardState().IsKeyDown(key)} mouseLeft={Game1.input.GetMouseState().LeftButton} windowActive={Game1.game1?.IsActive} " +
                $"minigame={Game1.currentMinigame?.GetType().Name ?? "none"} menu={Game1.activeClickableMenu?.GetType().Name ?? "none"} usingTool={Game1.player.UsingTool} " +
                $"rod: isTimingCast={rod.isTimingCast} castingPower={rod.castingPower:F3} castingTimerSpeed={rod.castingTimerSpeed} isCasting={rod.isCasting} " +
                $"inAir={rod.castedButBobberStillInAir} isFishing={rod.isFishing} hit={rod.hit} pullingOutOfWater={rod.pullingOutOfWater} fishCaught={rod.fishCaught}";
        }

        /// <summary>
        /// Makes one manual cast: presses the use-tool button by the chosen route, keeps it held
        /// until the rod's casting power reaches the target, then releases it and watches the
        /// bobber until it lands or the cast ends. All simulated input of the cast is released
        /// when it ends, also when the caller stops early.
        /// </summary>
        public static IEnumerable<object> Cast(IModHelper helper, InputDriver input, CastRoute route, float targetPower, CastObservation observation)
        {
            observation.TargetPower = targetPower;
            if (Game1.player?.CurrentTool is not FishingRod rod)
            {
                observation.Outcome = $"the current tool is not a fishing rod ({Game1.player?.CurrentTool?.QualifiedItemId ?? "none"})";
                yield break;
            }
            if (!InputDriver.TryGetUseToolKey(out Keys key, out SButton button, out string keyError))
            {
                observation.Outcome = keyError;
                yield break;
            }
            observation.Button = button.ToString();

            SmokeInputSimulator simulator = null;
            bool pressing = false;
            var timer = Stopwatch.StartNew();
            try
            {
                HideCursor();
                observation.MinimizedThroughout = WindowControl.IsMinimized();
                input.SetManual(true);

                if (route == CastRoute.GameInput)
                {
                    simulator = new SmokeInputSimulator { PressUseTool = true };
                    InputDriver.SetSimulator(simulator);
                }
                else
                {
                    if (Game1.currentMinigame == null)
                    {
                        observation.Outcome = "no minigame is running";
                        yield break;
                    }
                    Game1.currentMinigame.receiveKeyPress(key);
                    if (!rod.isTimingCast)
                    {
                        observation.FailureDetail = $"the key handler returned without starting a timing cast: {DescribeInputState(helper, rod, key, button)}";
                    }
                }
                input.Hold(button);
                pressing = true;

                // The key handler starts the timing cast synchronously.
                observation.SawTimingCast = rod.isTimingCast;

                while (true)
                {
                    yield return null;
                    HideCursor();
                    if (!WindowControl.IsMinimized()) observation.MinimizedThroughout = false;
                    observation.SawTimingCast |= rod.isTimingCast;

                    if (pressing)
                    {
                        if (rod.isTimingCast && rod.castingPower >= targetPower)
                        {
                            pressing = false;
                            observation.PowerAtReleaseRequest = rod.castingPower;
                            input.Release(button);
                        }
                        else if (observation.SawTimingCast && !rod.isTimingCast)
                        {
                            // The charge ended before the target power, so the cast was released early.
                            pressing = false;
                            observation.FailureDetail = $"the timing cast ended at power {rod.castingPower:F3} before the target {targetPower:F3} while the button was still being pressed: {DescribeInputState(helper, rod, key, button)}";
                            input.Release(button);
                        }
                        else
                        {
                            input.Hold(button);
                        }
                    }

                    bool inAir = rod.isCasting || rod.castedButBobberStillInAir;
                    if (inAir && observation.PowerFirstInAir < 0f)
                    {
                        observation.PowerFirstInAir = rod.castingPower;
                        // A recast may start on the landing tick before this coroutine resumes.
                        input.SetManual(false);
                    }

                    if (rod.isFishing && !rod.castedButBobberStillInAir)
                    {
                        observation.Landed = true;
                        observation.Outcome = "landed";
                        break;
                    }
                    if (!observation.SawTimingCast && !inAir && timer.ElapsedMilliseconds >= StartTimeoutMs)
                    {
                        observation.Outcome = $"no timing cast started within {StartTimeoutMs}ms";
                        if (observation.FailureDetail.Length == 0)
                        {
                            observation.FailureDetail = DescribeInputState(helper, rod, key, button);
                        }
                        break;
                    }
                    if (observation.PowerFirstInAir >= 0f && !inAir && !rod.isFishing)
                    {
                        observation.LandedOffWater = true;
                        observation.Outcome = "the bobber came down without fishing starting (not fishable water?)";
                        break;
                    }
                    if (observation.SawTimingCast && !rod.isTimingCast && !inAir && !Game1.player.UsingTool)
                    {
                        observation.Outcome = "the timing cast was cancelled before the bobber left the rod";
                        if (observation.FailureDetail.Length == 0)
                        {
                            observation.FailureDetail = DescribeInputState(helper, rod, key, button);
                        }
                        break;
                    }
                    if (timer.ElapsedMilliseconds >= StartTimeoutMs + FlightTimeoutMs)
                    {
                        observation.Outcome = $"timed out after {timer.ElapsedMilliseconds}ms before the bobber landed";
                        break;
                    }
                }

                Vector2 bobber = rod.bobber.Value;
                observation.BobberTile = new Point((int)(bobber.X / 64f), (int)(bobber.Y / 64f));
                observation.BobberTileFishable = observation.Landed && Game1.currentLocation != null && Game1.currentLocation.isTileFishable(observation.BobberTile.X, observation.BobberTile.Y);
                observation.PlayerTile = Game1.player.TilePoint;
                observation.Facing = Game1.player.FacingDirection;
            }
            finally
            {
                if (pressing)
                {
                    input.Release(button);
                }
                if (simulator != null)
                {
                    observation.SimulatorPressRead = !simulator.PressUseTool;
                    simulator.PressUseTool = false;
                    InputDriver.SetSimulator(null);
                }
                input.SetManual(false);
                observation.TotalMs = timer.ElapsedMilliseconds;
            }
        }
    }
}
