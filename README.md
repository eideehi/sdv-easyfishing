# Eidee Easy Fishing
Customizable Mod for easy fishing.

Watch the [Eidee Easy Fishing demo on YouTube](https://youtu.be/A5y5E_gzKJo) to see how to turn on the options, get a bite as soon as the bobber lands, make the fish follow your bar, and skip the minigame. English and Japanese captions are available.

[![Watch the Eidee Easy Fishing demo on YouTube — a farmer holding up a lionfish on a pier](docs/images/readme/demo-thumbnail.png)](https://youtu.be/A5y5E_gzKJo)

## Outline:
This mod makes fishing easier. Every feature can be customized from the configuration: skip the minigame, make the minigame easier, always find treasure, always catch double fish, and more.

## Config:
During the game, you can reload the configuration by pressing the F5 key, and turn the entire mod on or off by pressing the F6 key. You can change these keys in config.json.
Starting with version 1.1.1, you can now edit the configuration in the "[Generic Mod Config Menu](https://www.nexusmods.com/stardewvalley/mods/5098)"

![Easy Fishing options in Generic Mod Config Menu](docs/images/config-menu.jpg)

| Property                         | Description                                                                                                                                        |
| -------------------------------- | -------------------------------------------------------------------------------------------------------------------------------------------------- |
| Bite Faster                      | Fish bite as soon as your bobber lands, with no waiting time.                                                                                      |
| Hit Automatically                | Starts the minigame automatically when a fish bites, with no click needed. If "Skip Minigame" is enabled, the fish is caught outright.             |
| Always Find Treasure             | Treasure appears on every catch, even with "Skip Minigame" enabled.                                                                                |
| Always Golden Treasure           | Whenever treasure appears, whether naturally or forced, it is always a golden treasure chest.                                                      |
| Always Catch Double Fish         | Using Wild Bait always results in catching two fish.                                                                                               |
| Catch Double Fish With Any Bait  | Gives the double-fish chance with any bait, not just Wild Bait. Can be combined with "Always Catch Double Fish".                                   |
| Fish Appear Regardless of Season | Lets you catch fish that would normally be unavailable due to season, time of day, or weather, just like Magic Bait. Single-player only.           |
| Higher Chance for Rare Fish      | Makes harder-to-find fish more likely to bite, just like a Curiosity Lure. Single-player only.                                                     |
| Always Max Cast Power            | Casting power is always at its maximum.                                                                                                            |
| Cast At Fishing Bubbles          | Steers your cast onto the bubble spot when a normal cast could have reached it. Disabled by default.                                               |
| Widen Bubble Cast Assist         | Widens that steering to any bubble in the quarter you face. Requires *Cast At Fishing Bubbles*. Disabled by default.                               |
| Show Fishing Bubble Marker       | Draws a frame on the bubble spot showing whether a cast would be steered onto it. Disabled by default.                                             |
| Auto Recast                      | After you cast manually, advances each catch display and casts again. Can always be canceled (see the notes below). Disabled by default.           |
| Stop Auto Recast At Time         | Stops Auto Recast at this time and opens the game menu. Disabled by default.                                                                       |
| Auto Collect Fishing Treasure    | Moves fishing treasure and catch-menu items into your inventory automatically. Disabled by default.                                                |
| Skip Minigame                    | Skips the minigame and catches the fish outright, always counting as a perfect catch.                                                              |
| Catch Fish Easily                | In the minigame, the fish icon automatically chases the bar.                                                                                       |
| Catch Treasure Easily            | In the minigame, the treasure icon automatically chases the bar.                                                                                   |
| Always Reveal Fish Type          | Shows which fish you are catching during the minigame, even without a Sonar Bobber equipped.                                                       |
| Always Max Fish Quality          | Forces every caught fish to Iridium quality, ignoring Quality Bobber count, rod tier, and perfect-catch requirements.                              |
| Always Max Fish Size             | Forces every caught fish to its maximum recorded length, ignoring rod tier and the per-frame size penalty during the minigame.                     |
| Fish Movement Speed Multiplier   | Multiplier for the fish's movement speed in the minigame.                                                                                          |
| Progress Bar Decrease Multiplier | Multiplier for how quickly the capture progress bar decreases in the minigame.                                                                     |
| Progress Bar Increase Multiplier | Multiplier for how quickly the capture progress bar increases in the minigame.                                                                     |
| Treasure Catch Speed Multiplier  | Multiplier for how quickly treasure is caught in the minigame.                                                                                     |
| Reload Config                    | Sets the key for reloading the configuration. Available only in config.json.                                                                       |
| Toggle Mod                       | Sets the key for turning the entire mod on or off during the game. Available only in config.json.                                                  |
| Stop Auto Recast                 | Sets the key for stopping Auto Recast. Available only in config.json and disabled (`None`) by default.                                             |

## Stardew Valley 1.6 Notes:
Easy Fishing now covers the catch-side mechanics introduced in 1.6:

- **Challenge Bait** — Skip Minigame catches the remaining `challengeBaitFishes` count instead of a single fish, matching how the bait counts down on escapes.
- **Deluxe Bait** — The +12 px bar growth applied by the constructor is read back at catch time, so the mod's bar-position math stays correct.
- **Sonar Bobber** — The fish identity panel is honored as-equipped; *Always Reveal Fish Type* injects it without consuming a tackle slot.
- **Mastery (Fishing) golden treasure** — Post-added treasure (from *Always Find Treasure*) inherits the Mastery(1) golden roll (`< 0.25 + AverageDailyLuck`) so vanilla rolls are not changed.
- **Statue of Blessings (Blessing of Waters)** — Compatible: the mod's progress-bar multipliers stack on top of the game's reduced penalty modifier without replacing it.
- **Fish Frenzy** — Bite Faster zeros the bite timer, which already short-circuits the frenzy-time halving; it does not change when or where a frenzy appears.
- **Training Rod** — Skip Minigame inherits the rod's quality/size floors unless *Always Max Fish Quality* / *Always Max Fish Size* are enabled, in which case the override wins.
- **Tutorial first cast** — The 0.1 starting `distanceFromCatching` for the first-ever fish is preserved instead of being stomped to 0.3.

*Fish Appear Regardless of Season* and *Higher Chance for Rare Fish* are the only options that change the rules for **which** fish is selected. On rods with the matching bait or tackle slot, they temporarily equip Magic Bait or a Curiosity Lure while you wait for a bite. Empty slots work too. If all tackle slots are occupied, the lure temporarily replaces the first tackle. Once the game selects the fish, the mod restores your original equipment during the hit animation, before the treasure roll and minigame. This preserves effects like the Magnet's treasure bonus, the Cork Bobber's larger bar, and Challenge Bait's remaining fish count. The game consumes your actual bait and tackle as usual. The mod also restores the equipment when a cast ends, before saving and at day-end.

Magic Bait overrides Specific Bait targeting. *Fish Appear Regardless of Season* also suppresses Wild / Challenge / Deluxe Bait's faster bite-time multiplier on missed-bite re-rolls within the same cast (the first-bite timer is computed before the swap and uses the original bait correctly); enable *Bite Faster* if you want the bite-wait window to stay short regardless.

*Cast At Fishing Bubbles* moves the bobber onto the location's bubble spot, aiming at the middle of that tile so the cast picks up all three of the game's bubble effects at once: the faster bite, the deeper-water fish roll, and a fish frenzy's guaranteed species. It gives you nothing beyond those: fish size, fish quality, and treasure chance follow the game's own rules for the tile where the bobber lands. By default it only steers casts a player could have made by hand: the bubble must be far enough ahead to be a legal cast distance, no further than this cast's own reach, and no further to the side than you could have drifted the bobber during its flight. *Widen Bubble Cast Assist* accepts any bubble in the whole quarter you are facing, including one closer than a normal cast can land; it never makes a cast travel further. A bubble that is off screen, behind you, out of range, or on a tile the game will not let you fish is left alone with no message and no wasted cast — so when the assist declines, nothing appears to happen at all. Turn on *Show Fishing Bubble Marker* to see where the boundary actually is.

While a cast is being steered, moving no longer nudges the bobber: the mod holds it on the bubble for the whole flight. Casts started by *Auto Recast* are never steered; only casts you throw yourself are.

*Show Fishing Bubble Marker* works on its own and never changes where a cast lands. While *Cast At Fishing Bubbles* is off, it shows what that option would do. It draws a grey dashed frame on a bubble a cast would not be steered onto, and a pulsing green frame on one it would. While you are charging, the frame follows your current power and can switch as the bar fills; otherwise it shows what a fully charged cast would reach. During an *Auto Recast* loop it keeps showing what a manual cast could reach, even though the loop's own casts are not steered.

Recasts initiated by *Auto Recast* always use full power, regardless of *Always Max Cast Power*. After each catch, the mod advances the fish hold-up automatically so the loop can continue. A running loop can always be canceled with the player's current menu key or any movement key, or with controller Start, B, the D-pad, or the left stick. The input is only observed, so its normal game action still happens; in particular, using a movement key to steer an airborne bobber also cancels the loop.

Before each recast the mod predicts where a full-power cast from your current position and facing would land and stops the loop when that predicted tile is not fishable. This is a pre-dispatch prediction, not an absolute guarantee about the bobber's final tile: movement input can steer an airborne bobber, and the game can adjust an unsteered landing by one perpendicular tile. The loop also stops itself before a cast would drop your stamina to zero; it never eats food or restores stamina for you. The game requires more than 1 stamina to begin any cast. Above that threshold, casts that cost no stamina, such as those made with an Efficient rod, do not trigger that stop. Both the stamina stop and the optional stop time open the game menu. At the stop time, the mod reels in a line that is still waiting for a bite, but a fish that is already hooked is finished first, so leave some time before 2:00 AM. After the stop time you can keep fishing by hand; no new loop starts until the next day. The open menu pauses the clock in single-player. In local split-screen the clock keeps running while another player is active. In online play, opening the menu does not pause the clock.

*Auto Collect Fishing Treasure* is independent of *Auto Recast*. It transfers items from fishing treasure and catch menus into your inventory and closes the menu only when every item fits on that attempt. If an item fits only partially or not at all, its remainder stays in the menu, and the mod then leaves that menu entirely to you until you close it yourself — it will not take over again even if you free up space, and it never acts while you are holding an item on the cursor. While such a menu is open, *Auto Recast* also waits rather than starting the next cast.

**Multiplayer** disables *Fish Appear Regardless of Season* and *Higher Chance for Rare Fish*. Rod attachments sync between players, so the host could otherwise save a temporary replacement when a player disconnects. In local split-screen, players share mod settings and can stop their own *Auto Recast* loop independently. In multiplayer the mod briefly waits for the previous catch to sync before starting the next cast.

The progress bar multipliers affect the amount the bar changes from frame to frame. They do not replace the game's own bait, lure, or penalty rules.

## Contacts:
[Open an issue](https://github.com/eideehi/sdv-easyfishing/issues) for bug reports, questions, suggestions, and requests.

## Credits:
* Dependencies:
  * [Generic Mod Config Menu](https://www.nexusmods.com/stardewvalley/mods/5098)

# License:
Eidee Easy Fishing is developed and released under the [MIT license](./LICENSE), except for the APIs of the libraries it depends on.
