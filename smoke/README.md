# In-game smoke tests

`smoke/EideeEasyFishing.SmokeTest/` is a SMAPI mod that tests a build of Eidee Easy Fishing inside the real game. `scripts/smoke-run.sh` builds that mod and the mod under test, starts Stardew Valley through SMAPI with an isolated mods folder, runs the selected checks with the game window minimized, quits, and restores every user file a launch can touch. Each check reports `PASS`, `FAIL` or `SKIP`.

The smoke mod has no compile-time reference to Eidee Easy Fishing. It finds the loaded mod through SMAPI's mod registry and reads or sets its members by name, so one smoke build can test any build of the mod: `main`, a release, or a pull request checkout. When a check needs a member that the build under test does not have, the check fails and names the member. It never skips because of a missing member.

## Requirements

- WSL with Windows interop. The launcher uses `powershell.exe` and `tasklist.exe`.
- `bash`, `flock`, `jq`, `sha256sum` and the .NET SDK (`dotnet`).
- Stardew Valley with SMAPI. Set `SDV_GAME_DIR` to the game folder, the same variable the mod's build uses.
- Steam (or GOG Galaxy) running as usual. A run shows as "playing" in Steam, but it cannot unlock achievements (see the safety model).

## Running

```sh
# One launch: world checks, then the Fair, then the ice contest.
scripts/smoke-run.sh --session harness,world-recast,fair,ice --profile main

# A build from another checkout. Read "Contributor code" under the safety model first.
scripts/smoke-run.sh --mod-checkout /path/to/checkout --session harness,world-recast,fair,ice
```

- Each `--session` is one game launch. List check ids or group tags, separated by commas. The guard check `harness_guards_active` always runs first. Several sessions in one invocation run one after another (for controls, or to split a run).
- `--profile NAME` compares each check with `smoke/profiles/NAME.json` and reports "as expected" or "MISMATCH". A mismatch gives exit 1, and so does any FAIL, even an expected one.
- Both festivals run in one launch. The Fair runs first. Before the ice contest, the smoke hands over from the Fair (see "Festival hand-over" below). A session with only `ice` enters the ice contest directly.
- `--session CHECKS@config.json` runs that launch with the given `config.json` for the mod under test. Without one, the mod starts with a fresh default config. The cast checks set the options they need in memory and restore them afterwards. They never write the config file.
- `--lang en|ja|zh` sets the game language at the title screen for every launch. `harness_language_applied` checks it.
- `--deadline-sec N` (default 600) bounds a launch after the world is ready. `--startup-sec N` (default 180) bounds the wait for the world.
- `--accept-build-changes` lets a checkout build even when its build files differ from `main` (see the safety model).

Results go to `smoke/runs/<run-id>/`, which is git-ignored. The runs of the five newest launcher invocations are kept. Each run directory holds `smoke-lines.txt` (one line per check), `out/summary.json`, the screenshots in `out/`, the SMAPI log, and the launcher's safety comparison (`comparison.txt`).

Exit status (the highest of all sessions): `0` every check passed or was skipped and nothing differed, `1` a check failed, an id was refused, the guards failed, or the safety comparison found a difference, `2` refused before launch, `3` deadline, crash, or a missing or incomplete summary.

### Expected outcomes per build

`smoke/profiles/<build>.json` lists the outcome each check should have on a build: `main.json` for `main` at v1.4.0. Every listed check should pass, except `harness_language_applied` (SKIP without `--lang`) and `selftest_timeout` (always FAIL). On `main`, the positive controls (the cast driver, the first manual cast and its catch in each scenario, the contest screenshots) must still pass. If one fails, the harness or the game changed, not the feature.

### Self-tests and controls

```sh
scripts/smoke-run.sh --session selftest_timeout,harness   # timeout, cleanup, then the next checks run
scripts/smoke-run.sh --session selftest_hang              # the launcher's deadline kill and restore
scripts/smoke-run.sh --selftest-guard-fail --session harness   # guard failure: quits at the title screen, exit 1
```

## Safety model

- **Isolation.** The game runs with `--mods-path Mods-smoke`. That folder holds only the two smoke mods and a `SMAPI-config.json` that turns off update checks and console input. Builds run with deploy and zip packaging disabled, so the regular `Mods` folder is never written. The launcher refuses a `Mods-smoke` that is a link or that holds anything else.
- **No saves.** Each launch builds an unsaved new game in memory. Saving is blocked in three layers: `Game1.saveOnNewDay` is false, a prefix makes `SaveGame.Save` return without writing, and a day ending after the world is ready aborts the run. The launcher compares the content hashes of the Saves folder before and after each launch. A difference is reported, never "repaired".
- **No achievements.** Prefixes on the Steam and GOG Galaxy achievement calls block them.
- **Guards are tested first.** At the title screen, before a world exists, the smoke checks that every guard is installed and works (it calls `SaveGame.Save` without running it, and it calls the achievement method with an id that does not exist). If a guard fails, it quits without creating a world.
- **Festival hand-over.** To run both festivals in one launch, the smoke leaves the Fair the way a player does, then enters the Festival of Ice:
  1. It ends the Fair fishing minigame through the minigame's own Escape handling and waits for the results to finish and the minigame to close.
  2. It opens the festival's leave question (the one a player gets when walking off the map) and confirms it with the dialog's OK button. That runs the game's festival exit: a fade, a warp to the farm, and the clock set to 22:00. Nothing on that path starts a new day.
  3. When no event is active and the player can act on the farm, it runs the `Festival winter8` debug command. That command sets the date to winter 8 and the time to the festival's start, then warps to the Forest.

  The hand-over is safe for these reasons. Saves stay blocked: `saveOnNewDay` is false and `SaveGame.Save` is patched. The day-ending abort stays armed as a sentinel: if the day ended, the run would quit before any overnight save. The ice entry fails if the save guard's blocked-call count changes during the hand-over, or if the sentinel is not armed. The last festival of a run is never left. The run ends inside it.
- **Restore.** The launcher backs up `startup_preferences`, `default_options` and the ErrorLogs files before each launch and restores them afterwards. It moves files that the run created into the run directory. It compares the `Mods`, Saves and data-folder listings and reports any difference first.
- **Journal and recovery.** A journal in `${XDG_CACHE_HOME:-~/.cache}/eef-smoke/`, keyed to the game install, records each launch. If the launcher itself was killed, the next start compares everything against that launch's snapshots and refuses until it is clean. `scripts/smoke-run.sh --restore-pending` restores the backups while no game is running.
- **Owned process.** The launcher refuses to start while the game or SMAPI is running. It kills only the process it started, identified by PID and creation time.
- **Contributor code.** Building and running a pull request runs the contributor's code with your permissions, as testing it by hand does. The guards stop the game's own save and achievement flows, not malicious code. Review the diff before you run it. The launcher refuses a checkout whose build files (`*.csproj`, `*.props`, `*.targets`, `Directory.Build.*`, `NuGet.config`, `global.json`) differ from `main` unless you pass `--accept-build-changes`.
- **Do not play during a run.** If you start the game while a run is in progress, the launcher detects it, skips the settings and log restore, keeps the backups in the run directory and prints the restore command.
- **Focus window.** For about 9 s after each launch starts, until the world is ready, the game window is in front and has keyboard focus. Do not type during that time: the keys reach the game. After that the window stays minimized.

## Check catalog

| Check id | Groups | What it proves |
| --- | --- | --- |
| `harness_guards_active` | always, `harness` | Every guard is installed and passed its title-screen test, saving on a new day and the focus pause are off, and the window is minimized. |
| `harness_language_applied` | `harness` | The language given with `--lang` is the game's and SMAPI's language. SKIP without `--lang`. |
| `cast_driver_lands_partial_power` | `harness`, `cast` | With the window minimized, a simulated manual cast at the Beach pier (83,40) facing south releases near its partial target power (0.5) and lands on fishable water, and no simulated input is left behind. |
| `world_first_cast_and_catch` | `world-recast` | At the Beach spot, with the window minimized throughout, a manual cast at partial power lands on fishable water and its first catch completes. |
| `fair_first_cast_and_catch` | `fair` | At the Stardew Valley Fair, entered through the fishing booth question with 50g, a manual cast through the minigame's key handler lands on the pond and its first catch completes. |
| `fair_contest_scene_captured` | `fair` | A screenshot of the fishing minigame. The captured frame itself must show the minigame running with no fade. FAIL if no such frame is captured. |
| `ice_first_cast_and_catch` | `ice` | After the festival hand-over when the Fair ran first, the Festival of Ice is entered through the host's question and the main event. The smoke places the player on the tile facing an ice hole (70,33), and a manual cast lands in the hole and its first catch completes. |
| `ice_contest_scene_captured` | `ice` | A screenshot of the ice fishing contest, with the same rule for the captured frame. |
| `selftest_timeout` | `selftest` (by id only) | Leaves a held button, the input simulator hook and a changed mod option behind, then exceeds its 2 s timeout. It is reported as FAIL `timeout`, the cleanup message shows what was released and restored, and the next check runs. |
| `selftest_hang` | `selftest` (by id only) | Never finishes and has no timeout, for the launcher's deadline kill and restore. |

How the cast checks measure:

- A Harmony postfix on `FishingRod.beginUsing` records every cast attempt of the player's rod. That method is the one way every cast starts: the player's tool input, the Fair minigame, and a mod calling the rod. On later update ticks, the smoke records the casting power on the first tick the cast leaves the rod, the bobber tile on the first tick fishing starts, and the catch.
- The manual cast is made with the window minimized. In the world and the ice contest, the game's input simulator hook presses the use-tool button and a held SMAPI press keeps it down. In the Fair minigame, which does not read that hook, the smoke calls the minigame's own key handler with the use-tool key and holds the key with SMAPI. In both cases the button is released when the power reaches the target.
- The catch is driven by the mod's own options, set in memory: a faster bite, an automatic hook, a skipped minigame, automatic treasure collection, no maximum cast power, no bubble aiming and no stop time.

Each check has its own timeout. A check that exceeds it is reported as FAIL `timeout` and the run continues. Every check fails if the window was not minimized when it started, and the cast checks also fail if the window was restored during the manual cast. A check that needs an earlier check of the same scenario fails if that check was not selected. It skips if that check ran but did not complete. After every check, whatever its outcome, the runner releases all simulated input and clears the input simulator. It also restores the mod options and game state that the check changed. A festival's checks share one scenario, so their changes are restored after the last of them, before the hand-over to the next festival. A run-wide watchdog, the sum of the selected timeouts plus 60 s, fails the run and quits.

## Adding a check

1. Write the body as a coroutine `IEnumerable<object> Body(CheckContext context)` that yields once per update tick. Wait on game state with `Wait.Until(condition, timeoutMs, result)`, never on fixed delays. Report through `context.Pass`, `context.Fail` or `context.Skip`.
2. Change mod options only through `ModAccess.TrySetConfig`, which registers the restore in `context.Cleanup`. Register any other state you change in `context.Cleanup` as well. Report a missing member as FAIL with its name.
3. Add one line to `CheckCatalog.All`: `new SmokeCheck(IdConstant, new[] { TagConstant }, explicitOnly, timeoutMs, scenario, Body)`. Give each id and tag a string constant in `CheckCatalog`, and add new tags to `GroupTags`. The launcher reads this file to know which checks a session selects, so keep that one-line form.
4. Name checks by the behavior they prove (`world_first_cast_and_catch`), not by ticket or plan labels.
5. Add the expected outcome to every profile in `smoke/profiles/`.
6. Build with `dotnet build smoke/EideeEasyFishing.SmokeTest.sln -c Debug`, then run `./scripts/test-smoke-run.sh` for the launcher's offline tests.

## What stays manual

- **Screenshot review** (about 5 minutes per set): open the PNGs in `smoke/runs/<run-id>/out/` and check the festival scenes (the minigame pond and the ice contest with the player at the hole) for layout and anything that looks wrong. The smoke checks that a capture exists and is not blank. It does not judge what the capture shows.
- **Other languages**: run the sessions again with `--lang ja` or `--lang zh` to get screenshots in those languages.
- **Multiplayer** behavior is not covered.
