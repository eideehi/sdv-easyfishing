# In-game smoke tests

`smoke/EideeEasyFishing.SmokeTest/` is a SMAPI mod that tests a build of Eidee Easy Fishing inside the real game. `scripts/smoke-run.sh` builds that mod and the mod under test, starts Stardew Valley through SMAPI with an isolated mods folder, runs the selected checks with the game window minimized, quits, and restores every user file a launch can touch. Each check reports `PASS`, `FAIL` or `SKIP`.

The smoke mod has no compile-time reference to Eidee Easy Fishing. It finds the loaded mod through SMAPI's mod registry and reads or sets its members by name, so one smoke build can test any build of the mod: `main`, a release, or a pull request checkout. When a check needs a member that the build under test does not have, the check fails and names the member. It never skips because of a missing member.

## Requirements

- WSL with Windows interop. The launcher uses `powershell.exe` and `tasklist.exe`.
- `bash`, `flock`, `jq`, `sha256sum`, `timeout` and the .NET SDK (`dotnet`).
- Stardew Valley with SMAPI. Set `SDV_GAME_DIR` to the game folder, the same variable the mod's build uses.
- Steam (or GOG Galaxy) running as usual. A run shows as "playing" in Steam, but it cannot unlock achievements (see the safety model).

## Running

```sh
# One launch: world checks, gameplay, then the Fair, then the ice contest.
scripts/smoke-run.sh --session harness,world-recast,gameplay,fair,ice --profile main

# A build from another checkout. Read "Contributor code" under the safety model first.
scripts/smoke-run.sh --mod-checkout /path/to/checkout --session harness,world-recast,fair,ice

# Regression checks for the main branch, including mid-charge disable and in-flight cancellation.
scripts/smoke-run.sh --session harness,regression,stop,stop_time_reels_in_waiting_line,played_catch_counts,full_inventory_keeps_every_fish,toggle_during_charge,first_flight_movement_cancels_loop,landed_movement_cancels_loop --lang ja --profile main

# Two local players in the same game. No controller or second game installation needed.
scripts/smoke-run.sh --session multiplayer --lang ja --profile main
```

- Each `--session` is one game launch. List check ids or group tags, separated by commas. The guard check `harness_guards_active` always runs first. Several sessions in one invocation run one after another (for controls, or to split a run).
- `gameplay` selects the normal-fishing checks, except those marked "by id only" in the catalog below (finer tags: `stop`, `cancel`, `regression`). Use a finer tag or a check id to re-run only what a fix touched.
- `--profile NAME` compares each check with `smoke/profiles/NAME.json` and reports "as expected" or "MISMATCH". A mismatch gives exit 1, and so does any FAIL, even an expected one.
- Both festivals run in one launch. The Fair runs first. Before the ice contest, the smoke hands over from the Fair (see "Festival hand-over" below). A session with only `ice` enters the ice contest directly.
- `--session CHECKS@config.json` runs that launch with the given `config.json` for the mod under test. Keep session configs and profiles outside `Mods-smoke`, which the launcher replaces before every session. Without a session config, the mod starts with a fresh default config. The recast checks set the options they need in memory and restore them afterwards. They never write the config file.
- `--lang en|ja|zh` sets the game language at the title screen for every launch. `harness_language_applied` checks it.
- `--deadline-sec N` (default 600) bounds a launch after the world is ready. `--startup-sec N` (default 180) bounds the wait for the world.
- `--accept-build-changes` lets a checkout build even when its build files differ from `main` (see the safety model).

Results go to `smoke/runs/<run-id>/`, which is git-ignored. The runs of the five newest launcher invocations are kept. Each run directory holds `smoke-lines.txt` (one line per check), `out/summary.json`, the screenshots in `out/`, the SMAPI log, and the launcher's safety comparison (`comparison.txt`).

Exit status (the highest of all sessions): `0` every check passed or was skipped and nothing differed, `1` a check failed, an id was refused, the guards failed, or the safety comparison found a difference, `2` refused before launch, `3` deadline, crash, or a missing or incomplete summary.

### Local multiplayer

Run `--session multiplayer` in its own launch. To exercise both modes, pass `--session harness --session multiplayer`. The launcher rejects combinations like `--session harness,multiplayer` because joining a second player changes the world for the rest of the process. To isolate a failure, use `--session split_screen_join` to check the connection alone or `--session split_screen_fishing` to include setup and run the fishing test directly.

The smoke creates one cabin on a temporary farm. The game starts its own second screen and that screen selects the cabin's farmhand through the join menu. The host drives the test and its timeout. The farmhand acts in its own SMAPI update so each player sees their own inventory, rod, UI and mod state. The test starts one cast per player through `Farmer.BeginUsingTool`. It counts landings from each farmer's `TimesFished` and observes the mod's auto-recast rod on each screen.

On both the first cast and the automatic recast, the test holds off the bite until each screen sees the other player fishing with the correct bait, tackle and bobber tile. The peer must also have `isFishing` set. A bobber position alone can arrive even when the remote rod has stopped animating. After both views agree, the test captures the two screens and checks each view for a blank image. The guest's stop command goes through SMAPI's `ButtonPressed` event without sending input to Windows.

Inspect `out/summary.json` for the per-player results, `out/split_screen_fishing.png` for both views of the pier and `comparison.txt` for the file and process checks. The screenshot records the first automatic recast, before stopping the guest. A failed join reports the last connection stage. A timeout during fishing reports each player's last state. On a build with a shared auto-recast rod, a player can lose their loop when the other player's screen updates. The fishing check expects separate loops and reports this as a failure.

### Expected outcomes per build

`smoke/profiles/<build>.json` lists the outcome each check should have on a build: `main.json` for the current `main` checkout. The checks `stop_time_reels_in_waiting_line`, `played_catch_counts`, `full_inventory_keeps_every_fish`, `toggle_during_charge` and `first_flight_movement_cancels_loop` cover fixes since v1.4.0. The profile also lists `i18n_keys_complete`, the translation key check the launcher runs before the game. Every listed check should pass, except `harness_language_applied` (SKIP without `--lang`) and `selftest_timeout` (always FAIL). On `main`, the positive controls (the cast driver, the first manual cast and its catch in each scenario, the contest screenshots) must still pass. If one fails, the harness or the game changed, not the feature.

### Self-tests and controls

```sh
scripts/smoke-run.sh --session selftest_timeout,harness   # timeout, cleanup, then the next checks run
scripts/smoke-run.sh --session selftest_hang              # the launcher's deadline kill and restore
scripts/smoke-run.sh --selftest-guard-fail --session harness   # guard failure: quits at the title screen, exit 1
scripts/smoke-run.sh --session control_auto_recast_off,harness,world_recast_continues   # negative control
```

With `control_auto_recast_off`, automatic recasting stays off in that launch. `world_recast_continues` and the stamina, stop-time and movement stop checks must then fail and the cast driver must still pass. Judge that session by hand, not against a profile.

## Safety model

- **Isolation.** The game runs with `--mods-path Mods-smoke`. That folder holds only the two smoke mods and a `SMAPI-config.json` that turns off update checks and console input. Builds run with deploy and zip packaging disabled, so the regular `Mods` folder is never written. The launcher refuses a `Mods-smoke` that is a link or that holds anything else.
- **Local connection.** The multiplayer session starts a single SMAPI process. Before the game's split-screen server starts, the smoke restricts both Lidgren sockets to IPv4 loopback and requests an OS-assigned UDP port. It checks the actual endpoints, two distinct farmers and local-only status. The host and guest each disable saving. Quitting discards the temporary farm, cabin and both players' inventories.
- **No saves.** Each launch builds an unsaved new game in memory. Saving is blocked in three layers: `Game1.saveOnNewDay` is false, a prefix makes `SaveGame.Save` return without writing, and a day ending after the world is ready aborts the run. The launcher compares the content hashes of the Saves folder before and after each launch. A difference is reported, never "repaired".
- **No achievements.** Prefixes on the Steam and GOG Galaxy achievement calls block them.
- **Guards are tested first.** At the title screen, before a world exists, the smoke checks that every guard is installed and works (it calls `SaveGame.Save` without running it, and it calls the achievement method with an id that does not exist). If a guard fails, it quits without creating a world.
- **Festival hand-over.** To run both festivals in one launch, the smoke leaves the Fair the way a player does, then enters the Festival of Ice:
  1. It ends the Fair fishing minigame through the minigame's own Escape handling and waits for the results to finish and the minigame to close.
  2. It opens the festival's leave question (the one a player gets when walking off the map) and confirms it with the dialog's OK button. That runs the game's festival exit: a fade, a warp to the farm, and the clock set to 22:00. Nothing on that path starts a new day.
  3. When no event is active and the player can act on the farm, it runs the `Festival winter8` debug command. That command sets the date to winter 8 and the time to the festival's start, then warps to the Forest.

  The hand-over is safe for these reasons. Saves stay blocked: `saveOnNewDay` is false and `SaveGame.Save` is patched. The day-ending abort stays armed as a sentinel: if the day ended, the run would quit before any overnight save. The ice entry fails if the save guard's blocked-call count changes during the hand-over, or if the sentinel is not armed. The last festival of a run is never left. The run ends inside it.
- **Restore.** The launcher backs up `startup_preferences`, `default_options` and the ErrorLogs files before each launch and restores them afterwards. It moves files that the run created into the run directory. It compares the `Mods`, Saves and data-folder listings and reports any difference first.
- **Journal and recovery.** A journal in `${XDG_CACHE_HOME:-~/.cache}/eef-smoke/`, keyed to the game install, records each launch. If the launcher itself was killed, the next start compares everything against that launch's snapshots and refuses until it is clean. `scripts/smoke-run.sh --restore-pending` restores the backups while no game is running. This replaces the current settings with the copies from before that launch and keeps the replaced files in the run directory under `settings-replaced/`. If you changed settings in the game since then, keep the current files and clear the journal instead, with the command that the refused start prints.
- **Owned process.** The launcher refuses to start while the game or SMAPI is running. It kills only the process it started, identified by PID and creation time.
- **Contributor code.** Building and running a pull request runs the contributor's code with your permissions, as testing it by hand does. The guards stop the game's own save and achievement flows, not malicious code. Review the diff before you run it. The launcher refuses a checkout whose build files (`*.csproj`, `*.props`, `*.targets`, `Directory.Build.*`, `NuGet.config`, `global.json`) differ from `main` unless you pass `--accept-build-changes`.
- **Do not play during a run.** If you start the game while a run is in progress, the launcher detects it, skips the settings and log restore, keeps the backups in the run directory and prints the restore command.
- **Focus window.** The game can take keyboard focus during startup, typically for 10–15 seconds. Avoid typing until the window minimizes.

## Check catalog

| Check id | Groups | What it proves |
| --- | --- | --- |
| `harness_guards_active` | always, `harness` | Every guard is installed and passed its title-screen test, saving on a new day and the focus pause are off, and the window is minimized. |
| `harness_language_applied` | `harness`, `multiplayer` | The language given with `--lang` is the game's and SMAPI's language. SKIP without `--lang`. |
| `cast_driver_lands_partial_power` | `harness`, `cast` | With the window minimized, a simulated manual cast at the Beach pier (83,40) facing south releases near its partial target power (0.5) and lands on fishable water, and no simulated input is left behind. This is the positive control for every recast check. |
| `world_first_cast_and_catch` | `world-recast` | At the Beach spot, with the window minimized throughout, a manual cast at partial power lands on fishable water and its first catch completes. |
| `world_recast_continues` | `gameplay`, `regression` | After one manual cast and its catch at the Beach, at least two automatic casts land. The released power is not compared, so it passes on any build that recasts. |
| `stamina_stop_opens_game_menu` | `gameplay`, `stop` | From an armed loop at the Beach (first catch done, one automatic cast seen), stamina is set to the cost of one cast. The loop stops, the game menu opens, the stamina notice shows, no further cast starts and the player is not exhausted. |
| `stop_time_stops_recast` | `gameplay`, `stop` | From an armed loop, the stop time is set to the next 10-minute mark. No cast starts once the clock reaches it, the loop stops with the game menu open and the stop-time notice shows. |
| `stop_time_reels_in_waiting_line` | by id only | The stop time is reached while an armed loop waits for a bite that never comes. The empty line is reeled in, the original bait is back on the rod and the game menu opens. A manual cast after that shows the notice, does not arm the loop and stays in the water. |
| `movement_stops_recast` | `gameplay`, `stop` | From an armed loop, simulated movement input walks the player east along the pier between two casts. The loop stops with the build's no-water notice and no further cast starts. |
| `toggle_during_charge` | by id only | Disable the mod during a forced full charge and verify a partial cast with the same rod while the mod is off. |
| `played_catch_counts` | by id only | With Magic Bait and Curiosity Lure enabled and the tackle slot occupied, the played minigame retains the Cork Bobber and yields three fish for Challenge Bait and two for ordinary bait with forced doubles. Check the count at pull and hold-up, the original attachments and one bait consumed per cast. |
| `full_inventory_keeps_every_fish` | by id only | Two and three fish are caught together with treasure while the inventory has no room, or room for only one. Every fish ends up in the inventory or in the treasure menu, also with automatic collection and when the mod is turned off while the chest opens. |
| `first_flight_movement_cancels_loop` | by id only | A movement key pressed while the first cast is in the air stops the loop with the manual-stop notice. |
| `landed_movement_cancels_loop` | `gameplay`, `cancel` | A movement key pressed after the cast has landed disarms the loop with the manual-stop notice. A second cast repeats this with the left stick of a controller. |
| `treasure_auto_collected` | `gameplay`, `regression` | With treasure guaranteed through the mod's option, putting the caught fish away opens the treasure, and its items reach the inventory with no menu left open. Junk catches, which skip the minigame where treasure is decided, are put away and the cast repeated. |
| `toggle_hotkey_disables_mod` | `gameplay`, `regression` | The mod's toggle key, pressed with an armed loop, turns the mod off and disarms the loop. A second press turns the mod on again. The key writes the mod's `config.json` in `Mods-smoke`, which the launcher resets every run. |
| `first_cast_off_water_does_not_stop_silently` | `gameplay`, `stop` | With automatic recasting on, a first manual cast at minimum power from the Beach pier spot (83,40) facing up lands on the pier's planks (83,38), not in water. Within 10 s the mod must show one of its own stop notices, or keep the loop armed and attempt an automatic cast. FAIL when the loop is disarmed without a notice. The message reports the outcome, the armed state, the notices, the cast attempts and the manual cast's landing tile. |
| `fair_first_cast_and_catch` | `fair` | At the Stardew Valley Fair, entered through the fishing booth question with 50g, a manual cast through the minigame's key handler lands on the pond and its first catch completes. |
| `fair_contest_scene_captured` | `fair` | A screenshot of the fishing minigame. The captured frame itself must show the minigame running with no fade. FAIL if no such frame is captured. |
| `ice_first_cast_and_catch` | `ice` | After the festival hand-over when the Fair ran first, the Festival of Ice is entered through the host's question and the main event. The smoke places the player on the tile facing an ice hole (70,33), and a manual cast lands in the hole and its first catch completes. |
| `ice_contest_scene_captured` | `ice` | A screenshot of the ice fishing contest, with the same rule for the captured frame. |
| `split_screen_join` | `multiplayer` | Two local screens see the same host and farmhand in the unsaved world and the client is connected to this run's loopback server. |
| `split_screen_fishing` | `multiplayer` | Both catch and recast at the Beach. With `AlwaysMagicBait` and `AlwaysCuriosityLure` enabled, both retain their own equipment and see the other rod's bait, tackle and bobber tile. The guest stops and holds the next catch while the host lands a third cast. |
| `control_auto_recast_off` | `control` (by id only) | Keeps automatic recasting off in this launch's recast scenarios, as a negative control. |
| `selftest_timeout` | `selftest` (by id only) | Leaves a held button, the input simulator hook and a changed mod option behind, then exceeds its 2 s timeout. It is reported as FAIL `timeout`, the cleanup message shows what was released and restored, and the next check runs. |
| `selftest_hang` | `selftest` (by id only) | Never finishes and has no timeout, for the launcher's deadline kill and restore. |

How the gameplay checks set up and measure:

- Every check sets up its own state: it goes to its spot (closing any menu left open, which the notes name), selects a rod, fills the stamina and sets the mod options it needs in memory. A check that catches gets extra inventory room, and the inventory is put back exactly afterwards. A stop or cancel check first requires the loop to be armed on the rod in the player's hands. Afterwards the options, stamina and held bite are put back.
- Some checks hold the bite off: while such a check runs, the landed bobber's bite time is pushed out on every tick, so the bobber stays in the water.
- Key presses (movement keys, the toggle key) reach the mod through SMAPI's own `ButtonPressed` event. SMAPI raises that event only while the game window is active, so the smoke raises it itself while the window stays minimized; the game itself does not see such a press. Moving the player uses the game's input simulator instead, so the game walks the player.

How the cast checks measure:

- A Harmony postfix on `FishingRod.beginUsing` records every cast attempt of the player's rod. That method is the one way every cast starts: the player's tool input, the Fair minigame, and a mod calling the rod. On later update ticks, the smoke records the casting power on the first tick the cast leaves the rod, the bobber tile on the first tick fishing starts, and the catch.
- The manual cast is made with the window minimized. In the world and the ice contest, the game's input simulator hook presses the use-tool button and a held SMAPI press keeps it down. In the Fair minigame, which does not read that hook, the smoke calls the minigame's own key handler with the use-tool key and holds the key with SMAPI. In both cases the button is released when the power reaches the target.
- The catch is driven by the mod's own options, set in memory: a faster bite, an automatic hook, a skipped minigame, automatic treasure collection, no maximum cast power, no bubble aiming and no stop time.

Each check has its own timeout. A check that exceeds it is reported as FAIL `timeout` and the run continues. Every check fails if the window was not minimized when it started, and the cast checks also fail if the window was restored during the manual cast. A festival check that needs an earlier check of the same scenario fails if that check was not selected. It skips if that check ran but did not complete. After every check, whatever its outcome, the runner releases all simulated input and clears the input simulator. It restores the mod options and reusable fixtures. The dedicated multiplayer session discards the two-player world on exit. A festival's checks share one scenario, so their changes are restored after the last of them, before the hand-over to the next festival. A run-wide watchdog, the sum of the selected timeouts plus 60 s, fails the run and quits.

## Adding a check

1. Write the body as a coroutine `IEnumerable<object> Body(CheckContext context)` that yields once per update tick. Wait on game state with `Wait.Until(condition, timeoutMs, result)`, never on fixed delays. Report through `context.Pass`, `context.Fail` or `context.Skip`.
2. Change mod options only through `ModAccess.TrySetConfig`, which registers the restore in `context.Cleanup`. Register any other state you change in `context.Cleanup` as well. Report a missing member as FAIL with its name.
3. Add one line to `CheckCatalog.All`: `new SmokeCheck(IdConstant, new[] { TagConstant }, explicitOnly, timeoutMs, scenario, Body)`. Give each id and tag a string constant in `CheckCatalog`, and add new tags to `GroupTags`. The launcher reads this file to know which checks a session selects, so keep that one-line form.
4. Name checks by the behavior they prove (`world_first_cast_and_catch`), not by ticket or plan labels.
5. Add the expected outcome to every profile in `smoke/profiles/`.
6. Build with `dotnet build smoke/EideeEasyFishing.SmokeTest.sln -c Debug`, then run `./scripts/test-smoke-run.sh` for the launcher's offline tests.

## What stays manual

- **Screenshot review** (about 5 minutes per set): open the PNGs in `smoke/runs/<run-id>/out/` and check both co-op views (two rods, two bobbers and readable auto-recast text on each side) and the festival scenes (the minigame pond and the ice contest with the player at the hole) for layout and anything that looks wrong. The smoke checks that a capture exists and is not blank. It does not judge what the capture shows.
- **Other languages**: run the sessions again with `--lang ja` or `--lang zh` to get screenshots in those languages.
- **Remote multiplayer.** The split-screen check covers two local screens in one process. Separate computers, online services, connection loss and physical controller input still need separate testing.
