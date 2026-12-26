using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Microsoft.Xna.Framework.Input;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewValley;
using StardewValley.Tools;

namespace EideeEasyFishing.SmokeTest
{
    /// <summary>HUD message helpers: the mod's stop notices are error messages.</summary>
    internal static class Hud
    {
        public static HashSet<HUDMessage> Snapshot() => new(Game1.hudMessages);

        /// <summary>
        /// Removes messages with this text. An identical error message is merged into the one on
        /// screen instead of being added, so a check clears it before the event it waits for.
        /// </summary>
        public static void Remove(string text)
        {
            Game1.hudMessages.RemoveAll(message => message.message == text);
        }

        public static bool Has(string text) => Game1.hudMessages.Any(message => message.message == text);

        public static string Describe(IEnumerable<HUDMessage> messages)
        {
            return "[" + string.Join("; ", messages.Select(message => $"\"{message.message?.Replace("\n", "\\n")}\"")) + "]";
        }

        public static string DescribeAll() => Describe(Game1.hudMessages);
    }

    /// <summary>
    /// Delivers a button press to the mods' button handlers while the window is minimized. SMAPI
    /// raises its button events only while the game window is active, so this raises SMAPI's own
    /// <c>ButtonPressed</c> event the way SMAPI does for a real press; only that window gate is
    /// skipped. The game itself does not see the press.
    /// </summary>
    internal static class ModButtonPress
    {
        public static bool TryRaise(IModHelper helper, SButton button, out string error)
        {
            error = null;
            try
            {
                Type coreType = typeof(IModHelper).Assembly.GetType("StardewModdingAPI.Framework.SCore");
                object core = coreType?.GetProperty("Instance", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(null);
                object events = core?.GetType().GetField("EventManager", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(core);
                object pressed = events?.GetType().GetField("ButtonPressed")?.GetValue(events);
                ConstructorInfo constructor = typeof(ButtonPressedEventArgs).GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic).FirstOrDefault(candidate => candidate.GetParameters().Length == 3);
                MethodInfo raise = pressed?.GetType().GetMethod("Raise", new[] { typeof(ButtonPressedEventArgs) });
                if (raise == null || constructor == null)
                {
                    error = "missing member StardewModdingAPI.Framework.SCore.Instance.EventManager.ButtonPressed.Raise(ButtonPressedEventArgs) or the ButtonPressedEventArgs constructor";
                    return false;
                }
                object args = constructor.Invoke(new object[] { button, helper.Input.GetCursorPosition(), Game1.input });
                raise.Invoke(pressed, new[] { args });
                return true;
            }
            catch (Exception ex)
            {
                error = $"raising ButtonPressed for {button} failed: {ex.GetType().Name}: {ex.InnerException?.Message ?? ex.Message}";
                return false;
            }
        }

        /// <summary>The first keyboard key bound to an action, as a SMAPI button.</summary>
        public static bool TryGetKeyboardButton(InputButton[] bindings, string action, out SButton button, out string error)
        {
            button = SButton.None;
            error = null;
            InputButton binding = (bindings ?? Array.Empty<InputButton>()).FirstOrDefault(candidate => candidate.key != Keys.None);
            if (binding.key == Keys.None)
            {
                error = $"no keyboard key is bound to {action}";
                return false;
            }
            button = binding.ToSButton();
            return true;
        }
    }

    /// <summary>Player state the gameplay checks prepare and read: stamina, inventory, menus and the rod.</summary>
    internal static class Spots
    {
        public const int FacingUp = 0;
        public const int FacingDown = 2;

        /// <summary>Fills the player's stamina for this check and registers putting the previous value back.</summary>
        public static void FillStamina(CleanupList cleanup)
        {
            float previous = Game1.player.Stamina;
            Game1.player.Stamina = Game1.player.MaxStamina;
            cleanup.Add($"stamina={previous:F1}", () =>
            {
                Game1.player.Stamina = previous;
                return null;
            });
        }

        // Extra inventory slots for the catches of one check. With the starting inventory only six
        // slots are free, and a catch that does not fit opens a menu the mod leaves to the player.
        private const int RoomForCatches = 24;

        /// <summary>
        /// Adds inventory room for this check's catches and registers putting the inventory back
        /// exactly: the same items and stacks in the same slots, the same size and selected slot.
        /// </summary>
        public static void KeepInventory(CleanupList cleanup)
        {
            Farmer player = Game1.player;
            int maxItems = player.MaxItems;
            int count = player.Items.Count;
            int selected = player.CurrentToolIndex;
            var slots = player.Items.Select(item => (Item: item, Stack: item?.Stack ?? 0)).ToList();
            player.increaseBackpackSize(RoomForCatches);
            cleanup.Add("put the inventory back", () =>
            {
                for (int index = 0; index < slots.Count; index++)
                {
                    player.Items[index] = slots[index].Item;
                    if (slots[index].Item != null) slots[index].Item.Stack = slots[index].Stack;
                }
                while (player.Items.Count > count) player.Items.RemoveAt(player.Items.Count - 1);
                player.MaxItems = maxItems;
                player.CurrentToolIndex = selected;
                return player.Items.Count == count ? null : $"the inventory has {player.Items.Count} slots instead of {count}";
            });
        }

        /// <summary>Registers closing any menu still open after the check, such as a stop's game menu or a treasure menu.</summary>
        public static void CloseMenuAfterwards(CleanupList cleanup)
        {
            cleanup.Add("closed any menu left open", () =>
            {
                if (Game1.activeClickableMenu != null) Game1.exitActiveMenu();
                return Game1.activeClickableMenu == null ? null : $"{Game1.activeClickableMenu.GetType().Name} is still open";
            });
        }

        /// <summary>The total number of items in the player's inventory, stacks counted.</summary>
        public static int InventoryItemCount() => Game1.player.Items.Where(item => item != null).Sum(item => item.Stack);

        public static FishingRod CurrentRod => Game1.player?.CurrentTool as FishingRod;
    }
}
