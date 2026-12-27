#!/usr/bin/env bash
#
# Build Eidee Easy Fishing and its smoke mod, run in-game smoke sessions in
# Stardew Valley through SMAPI with the isolated mods folder Mods-smoke, and
# restore every user file a launch can touch.
#
# Usage:
#   scripts/smoke-run.sh --session CHECKS[@CONFIG] [--session ...] [options]
#   scripts/smoke-run.sh --restore-pending
#
#   --session CHECKS[@CONFIG]
#                         One game launch. CHECKS is a comma-separated list of
#                         smoke check ids or group tags, each starting with a
#                         letter or digit; CONFIG (optional) is a config.json
#                         for the mod under test in that launch. Sessions run
#                         one after another, each with its own run id. Use a
#                         separate --session multiplayer for split-screen checks.
#   --mod-checkout DIR    Git checkout of Eidee Easy Fishing to build and test
#                         (default: this repository).
#   --accept-build-changes
#                         Build the checkout even when the build inputs of its
#                         mod project or root (*.csproj, *.props, *.targets,
#                         Directory.Build.*, NuGet.config, global.json) differ
#                         from main.
#   --startup-sec N       Seconds to wait for the smoke's world-ready marker
#                         after launch (default 180).
#   --deadline-sec N      Seconds the run may take after the world-ready marker
#                         (default 600).
#   --selftest-guard-fail Pass --eef-smoke-selftest-guard-fail to every launch.
#   --lang en|ja|zh       Pass --eef-smoke-lang <code> to every launch: the smoke
#                         sets that game language at the title screen.
#   --profile NAME|PATH   Compare every check status with an expected-outcome
#                         profile (NAME: smoke/profiles/NAME.json). Each check is
#                         reported "as expected" or "MISMATCH"; a mismatch gives
#                         exit 1, and so does any FAIL, even an expected one.
#   --selftest-inactive   One launch without the smoke flags (only --mods-path
#                         Mods-smoke --no-terminal): waits up to --startup-sec
#                         for the smoke mod's "inactive" line in the new SMAPI
#                         log, checks that no [EEF Smoke] line appears, kills
#                         the game, restores and compares. Exit 3 when the line
#                         was seen and the game had to be killed (the expected
#                         outcome), 1 when the line was missing or a smoke line
#                         appeared. Not combinable with --session, --profile,
#                         --lang or --selftest-guard-fail.
#   --restore-pending     Only restore the settings and ErrorLogs files of an
#                         unfinished run (the game-keyed journal) from its
#                         backups, compare, then exit. Refused while Stardew
#                         Valley or SMAPI runs.
#
# What a run does: takes a lock keyed to the game install (device and inode of
# SDV_GAME_DIR) in ${XDG_CACHE_HOME:-~/.cache}/eef-smoke/; checks the journal
# an earlier run left there, from any worktree, without restoring anything; refuses to start when the game or SMAPI is running, SDV_GAME_DIR is
# unusable, Mods-smoke or the StardewValley data folders are links, Mods-smoke
# holds unexpected entries, or the checkout's build inputs differ from main;
# builds both projects with deploy and zip disabled into the run directory;
# then for each session backs up the settings and ErrorLogs files of the
# StardewValley data folder and snapshots Saves and Mods, writes the journal,
# installs the two mods into Mods-smoke, launches SMAPI as an owned process
# (PID and creation time), waits (startup cap, then the deadline), kills only
# that process on a timeout, collects the results, restores the files and
# compares everything with the snapshots. Results go to smoke/runs/<run-id>/;
# the runs of the five newest invocations are kept.
#
# Exit status (the highest of all sessions):
#   0  every selected check passed or was skipped, and the safety comparison
#      matched
#   1  a check failed or was refused, the smoke's guard verification failed,
#      or the safety comparison found a difference (reported first)
#   2  refused before launch
#   3  deadline or startup timeout (the game was killed), crash (including a
#      SMAPI-crash.txt from the run), launch failure, or a missing, incomplete
#      or malformed summary.json
#
# Environment:
#   SDV_GAME_DIR   The Stardew Valley install folder (as for the build).
#   XDG_CACHE_HOME Parent of the eef-smoke folder holding the lock and journal
#                  (default ~/.cache).
#   EEF_SMOKE_TEST_RUNS_DIR, EEF_SMOKE_TEST_STARDEW_DATA_DIR, EEF_SMOKE_TEST_STATE_DIR
#                  Test-only overrides for smoke/runs, the StardewValley data
#                  folder and the lock/journal folder, used by
#                  scripts/test-smoke-run.sh with temporary folders.
#
set -euo pipefail

usage() {
    echo "usage: scripts/smoke-run.sh --session CHECKS[@CONFIG] [--session ...] [--mod-checkout DIR]" >&2
    echo "                            [--accept-build-changes] [--startup-sec N] [--deadline-sec N]" >&2
    echo "                            [--selftest-guard-fail] [--lang en|ja|zh] [--profile NAME|PATH]" >&2
    echo "       scripts/smoke-run.sh --selftest-inactive [--mod-checkout DIR] [--startup-sec N]" >&2
    echo "       scripts/smoke-run.sh --restore-pending" >&2
}

refuse() {
    echo "refused: $*" >&2
    exit 2
}

script_dir="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" &>/dev/null && pwd)"
repo_root="$(cd -- "$script_dir/.." &>/dev/null && pwd)"
# shellcheck source=lib/smoke-safety.sh
source "$script_dir/lib/smoke-safety.sh"

mod_checkout="$repo_root"
accept_build_changes="no"
startup_sec=180
deadline_sec=600
selftest_guard_fail="no"
lang=""
profile=""
selftest_inactive="no"
restore_pending="no"
session_checks=()
session_configs=()
token_pattern='[A-Za-z0-9][A-Za-z0-9_-]*'

while [[ $# -gt 0 ]]; do
    case "$1" in
        --session)
            [[ $# -ge 2 ]] || { usage; refuse "--session needs a value"; }
            spec="$2"
            checks="${spec%%@*}"
            config=""
            [[ "$spec" == *@* ]] && config="${spec#*@}"
            # Each token starts with a letter or digit, so none can pass as a
            # SMAPI or smoke option such as --mods-path.
            if [[ ! "$checks" =~ ^$token_pattern(,$token_pattern)*$ ]]; then
                refuse "--session checks are comma-separated ids that start with a letter or digit and hold only letters, digits, '-' and '_' (got: $checks)"
            fi
            if [[ -n "$config" ]]; then
                [[ -f "$config" ]] || refuse "session config not found: $config"
                jq -e 'type == "object"' "$config" >/dev/null 2>&1 || refuse "session config is not a JSON object: $config"
                config="$(realpath -e -- "$config")"
            elif [[ "$spec" == *@ ]]; then
                refuse "--session has an empty config path: $spec"
            fi
            session_checks+=("$checks")
            session_configs+=("$config")
            shift
            ;;
        --mod-checkout)
            [[ $# -ge 2 ]] || { usage; refuse "--mod-checkout needs a directory"; }
            mod_checkout="$2"
            shift
            ;;
        --accept-build-changes)
            accept_build_changes="yes"
            ;;
        --startup-sec | --deadline-sec)
            if [[ $# -lt 2 || ! "$2" =~ ^[1-9][0-9]*$ ]]; then
                usage
                refuse "$1 needs a whole number of seconds"
            fi
            if [[ "$1" == "--startup-sec" ]]; then startup_sec="$2"; else deadline_sec="$2"; fi
            shift
            ;;
        --selftest-guard-fail)
            selftest_guard_fail="yes"
            ;;
        --profile)
            [[ $# -ge 2 && -n "$2" ]] || { usage; refuse "--profile needs a profile name or a path"; }
            if [[ "$2" == */* || "$2" == *.json ]]; then
                profile="$2"
            elif [[ "$2" =~ ^[A-Za-z0-9][A-Za-z0-9._-]*$ ]]; then
                profile="$repo_root/smoke/profiles/$2.json"
            else
                refuse "--profile name has letters, digits, '.', '_' and '-' only (got: $2)"
            fi
            [[ -f "$profile" ]] || refuse "profile not found: $profile"
            sms_validate_profile "$profile" ||
                refuse "profile is malformed (needs {\"description\": string, \"expected\": {id: PASS|FAIL|SKIP}}): $profile"
            profile="$(realpath -e -- "$profile")"
            shift
            ;;
        --lang)
            [[ $# -ge 2 ]] || { usage; refuse "--lang needs one of: en, ja, zh"; }
            case "$2" in
                en | ja | zh) lang="$2" ;;
                *) refuse "--lang must be exactly en, ja or zh (got: $2)" ;;
            esac
            shift
            ;;
        --selftest-inactive)
            selftest_inactive="yes"
            ;;
        --restore-pending)
            restore_pending="yes"
            ;;
        -h | --help)
            usage
            exit 0
            ;;
        *)
            usage
            refuse "unknown argument: $1"
            ;;
    esac
    shift
done

if [[ "$selftest_inactive" == "yes" ]]; then
    if (( ${#session_checks[@]} > 0 )) || [[ -n "$profile" || -n "$lang" || "$selftest_guard_fail" == "yes" || "$restore_pending" == "yes" ]]; then
        refuse "--selftest-inactive is one launch without smoke flags; it does not combine with --session, --profile, --lang, --selftest-guard-fail or --restore-pending"
    fi
    # One session; its checks name only the run, they are not passed to the game.
    session_checks=("selftest-inactive")
    session_configs=("")
elif [[ "$restore_pending" == "yes" ]]; then
    (( ${#session_checks[@]} == 0 )) || refuse "--restore-pending takes no sessions"
elif (( ${#session_checks[@]} == 0 )); then
    usage
    refuse "give at least one --session"
fi

missing_tools=()
for tool in timeout flock jq sha256sum git realpath stat tasklist.exe powershell.exe wslpath dotnet; do
    command -v "$tool" &>/dev/null || missing_tools+=("$tool")
done
(( ${#missing_tools[@]} == 0 )) || refuse "missing tools (this script runs under WSL): ${missing_tools[*]}"

if [[ -n "${EEF_SMOKE_TEST_RUNS_DIR:-}${EEF_SMOKE_TEST_STARDEW_DATA_DIR:-}${EEF_SMOKE_TEST_STATE_DIR:-}" ]]; then
    echo "note: test overrides in effect (EEF_SMOKE_TEST_RUNS_DIR / EEF_SMOKE_TEST_STARDEW_DATA_DIR / EEF_SMOKE_TEST_STATE_DIR)"
fi

# The lock is keyed to the game install, so it needs the install first.
[[ -n "${SDV_GAME_DIR:-}" ]] || refuse "SDV_GAME_DIR is not set"
[[ -f "$SDV_GAME_DIR/StardewModdingAPI.exe" ]] || refuse "SDV_GAME_DIR has no StardewModdingAPI.exe: $SDV_GAME_DIR"
game_dir="$(realpath -e -- "$SDV_GAME_DIR")" || refuse "cannot resolve SDV_GAME_DIR: $SDV_GAME_DIR"

# One run per game install at a time, for the whole invocation, whichever
# checkout, worktree, shell or path spelling it starts from: the lock and the
# journal are named from the install's device and inode in a fixed per-user
# folder. The lock goes with this process.
state_dir="${EEF_SMOKE_TEST_STATE_DIR:-${XDG_CACHE_HOME:-$HOME/.cache}/eef-smoke}"
mkdir -p -- "$state_dir" || refuse "cannot create $state_dir"
game_key="$(sms_game_key "$game_dir")" || refuse "cannot read the identity of $game_dir"
lock_file="$state_dir/$game_key.lock"
journal="$state_dir/$game_key.active"
exec 9>"$lock_file" || refuse "cannot open the lock file $lock_file"
flock -n 9 || refuse "another scripts/smoke-run.sh run holds $lock_file (same game install)"

runs_dir="${EEF_SMOKE_TEST_RUNS_DIR:-$repo_root/smoke/runs}"
mkdir -p -- "$runs_dir" || refuse "cannot create $runs_dir"
runs_dir="$(realpath -e -- "$runs_dir")"
restore_command="scripts/smoke-run.sh --restore-pending"

data_dir="$(sms_resolve_data_dir)" || refuse "could not resolve the StardewValley data folder (ApplicationData known folder)"
if ! problem="$(sms_check_data_dir "$data_dir")"; then
    refuse "StardewValley data folder: $problem"
fi

print_comparison() {
    local run_dir="$1"
    if [[ -f "$run_dir/comparison.txt" ]]; then
        cat -- "$run_dir/comparison.txt"
    fi
}

print_pending_restore() {
    local run_dir="$1"
    echo "         The pre-run copies are kept in $run_dir/backup." >&2
    echo "         With the game closed, restore the settings and ErrorLogs files with: $restore_command" >&2
    echo "         A Saves or Mods difference is never repaired: review it yourself." >&2
    echo "         Once you have reviewed the differences and want to keep the current files, clear the journal with:" >&2
    echo "           rm -- '$journal'" >&2
}

any_game_running() {
    local procs
    if ! procs="$(sms_game_processes)"; then
        echo "the Windows process list is unreadable (tasklist.exe)"
        return 0
    fi
    if [[ -n "$procs" ]]; then
        echo "Stardew Valley or SMAPI is running (PID image: $(tr '\n' ';' <<<"$procs"))"
        return 0
    fi
    return 1
}

# ---------------------------------------------------------------------------
# Journal left by an earlier invocation (never restored automatically)
# ---------------------------------------------------------------------------
if [[ -e "$journal" ]]; then
    j_run_id="$(sms_journal_get "$journal" run_id)"
    j_run_dir="$(sms_journal_get "$journal" run_dir)"
    j_data_dir="$(sms_journal_get "$journal" data_dir)"
    if [[ "$j_data_dir" != "$data_dir" ]]; then
        refuse "the unfinished run $j_run_id in $journal was made for another StardewValley folder ($j_data_dir); restore it by hand from $j_run_dir/backup"
    fi
    if reason="$(any_game_running)"; then
        refuse "an unfinished run ($j_run_id, journal $journal) exists and $reason; close the game and re-run"
    fi
    if [[ "$restore_pending" == "yes" ]]; then
        echo "Restoring the settings and ErrorLogs files of run $j_run_id from its backups."
        set +e
        sms_finish_from_journal "$journal"
        rc=$?
        set -e
        case "$rc" in
            0)
                print_comparison "$j_run_dir"
                echo "Restored run $j_run_id; the safety comparison matched and the journal was cleared."
                exit 0
                ;;
            1)
                print_comparison "$j_run_dir"
                echo "error: the settings and ErrorLogs files of run $j_run_id were restored, but differences remain (above)." >&2
                echo "       The journal $journal is kept." >&2
                print_pending_restore "$j_run_dir"
                exit 1
                ;;
            10 | 11 | 12)
                print_comparison "$j_run_dir"
                refuse "a Stardew Valley or SMAPI process is running (or the process list is unreadable); nothing was restored"
                ;;
            *)
                print_comparison "$j_run_dir"
                echo "error: the restore of run $j_run_id failed; the journal and backups in $j_run_dir are kept." >&2
                exit 1
                ;;
        esac
    fi
    echo "Found the unfinished run $j_run_id (journal $journal, run directory $j_run_dir); comparing with its snapshots."
    set +e
    differences="$(sms_recovery_check "$journal")"
    rc=$?
    set -e
    case "$rc" in
        0)
            echo "Run $j_run_id: everything equals its pre-run snapshots; cleared the journal."
            ;;
        1)
            printf '%s\n' "$differences" >&2
            echo "error: the unfinished run $j_run_id is not resolved (above)." >&2
            echo "       Nothing is restored automatically: a normal game session since then may have changed these files." >&2
            print_pending_restore "$j_run_dir"
            refuse "the restore of run $j_run_id is pending"
            ;;
        *)
            refuse "an unfinished run ($j_run_id) exists and a game process is running or the process list is unreadable"
            ;;
    esac
elif [[ "$restore_pending" == "yes" ]]; then
    echo "Nothing to restore: no $journal."
    exit 0
fi

# ---------------------------------------------------------------------------
# Refusal checks
# ---------------------------------------------------------------------------
if reason="$(any_game_running)"; then
    refuse "$reason; close it and re-run"
fi

if ! problem="$(sms_validate_mods_smoke "$game_dir")"; then
    refuse "Mods-smoke: $problem"
fi

# Check all sessions before the first install, which replaces the previous smoke mods.
for config in "${session_configs[@]}" "$profile"; do
    [[ -n "$config" ]] || continue
    input="$(realpath -e -- "$config")" || refuse "cannot resolve $config"
    if [[ "${input,,}" == "${game_dir,,}/mods-smoke/"* ]]; then
        refuse "copy the session config or profile outside Mods-smoke before running: $config"
    fi
done

[[ -d "$mod_checkout" ]] || refuse "mod checkout not found: $mod_checkout"
mod_checkout="$(realpath -e -- "$mod_checkout")"
mod_project_dir="$mod_checkout/EideeEasyFishing"
[[ -f "$mod_project_dir/EideeEasyFishing.csproj" ]] || refuse "no EideeEasyFishing/EideeEasyFishing.csproj in $mod_checkout"
set +e
changed_inputs="$(sms_changed_build_inputs "$mod_checkout")"
rc=$?
set -e
(( rc == 0 )) || refuse "could not compare the build inputs of $mod_checkout with main (is it a git checkout with a main branch?)"
if [[ -n "$changed_inputs" ]]; then
    if [[ "$accept_build_changes" == "yes" ]]; then
        echo "warning: building despite build inputs that differ from main (--accept-build-changes):" >&2
        sed 's/^/           /' <<<"$changed_inputs" >&2
    else
        echo "The build inputs of $mod_checkout differ from main:" >&2
        sed 's/^/  /' <<<"$changed_inputs" >&2
        refuse "build inputs differ from main; review them and re-run with --accept-build-changes"
    fi
fi

smoke_project_dir="$repo_root/smoke/EideeEasyFishing.SmokeTest"
smoke_sln="$repo_root/smoke/EideeEasyFishing.SmokeTest.sln"
[[ -f "$smoke_sln" && -f "$smoke_project_dir/manifest.json" ]] || refuse "smoke project not found under $repo_root/smoke"

# ---------------------------------------------------------------------------
# Run ids, check catalog, builds (deploy and zip disabled)
# ---------------------------------------------------------------------------
base_id="$(date +%Y%m%d-%H%M%S)-$(od -An -N4 -tx1 /dev/urandom | tr -d ' \n')"
run_ids=()
for i in "${!session_checks[@]}"; do
    run_ids+=("$base_id-s$((i + 1))")
done
first_run_dir="$runs_dir/${run_ids[0]}"
build_dir="$first_run_dir/build"
mods_baseline="$first_run_dir/snapshots"
mkdir -p -- "$build_dir" || refuse "cannot create $build_dir"
echo "Runs: ${run_ids[*]} (results in $runs_dir)"

# The summary of each session is validated against the checks the smoke mod
# selects, read from the catalog source the smoke mod is built from.
catalog_file="$first_run_dir/check-catalog.txt"
sms_read_catalog "$smoke_project_dir/CheckCatalog.cs" >"$catalog_file" ||
    refuse "could not read the smoke check catalog from $smoke_project_dir/CheckCatalog.cs"

# Validate every session before building or launching the first one.
session_expected=()
if [[ "$selftest_inactive" != "yes" ]]; then
    for checks in "${session_checks[@]}"; do
        expected="$(sms_expected_checks "$catalog_file" "$checks")" || refuse "invalid session: $checks"
        session_expected+=("$expected")
    done
fi

# Translation-key completeness of the mod under test, once per invocation. It is
# reported as the check i18n_keys_complete in every session; a FAIL never stops
# the run.
i18n_output="$("$script_dir/check-i18n.sh" "$mod_project_dir" 2>&1)" && i18n_rc=0 || i18n_rc=$?
printf '%s\n' "$i18n_output" >"$first_run_dir/i18n-check.txt"
if (( i18n_rc == 0 )); then
    i18n_status="PASS"
else
    i18n_status="FAIL"
fi
i18n_summary="$(paste -sd';' <<<"$i18n_output" | sed 's/;/; /g')"
[[ -n "$i18n_summary" ]] || i18n_summary="no locale files"
(( i18n_rc <= 1 )) || i18n_summary="could not check: $i18n_summary"
echo "i18n_keys_complete $i18n_status: $i18n_summary"

# Mods/ is snapshotted before the builds and compared after them, even when a
# build fails, so a build that deploys despite the flags is caught before any
# launch.
sms_snapshot_mods "$game_dir" "$mods_baseline" || refuse "could not snapshot $game_dir/Mods"

build_failed=""
build_project() {
    # $1 label, $2 project or solution, $3 output dir, $4 log file
    echo "Building $1 ..."
    # The build must not inherit the lock descriptor, and must not leave compiler or MSBuild
    # servers running: a lingering server that inherited it would hold the lock after this run.
    if ! dotnet build "$2" --nologo --disable-build-servers -p:EnableModDeploy=false -p:EnableModZip=false "-p:OutputPath=$3/" >"$4" 2>&1 9>&-; then
        tail -n 30 -- "$4" >&2
        build_failed="the $1 build failed (log: $4)"
    fi
}
build_project "mod ($mod_checkout)" "$mod_project_dir/EideeEasyFishing.csproj" "$build_dir/mod" "$build_dir/build-mod.log"
[[ -n "$build_failed" ]] || build_project "smoke mod" "$smoke_sln" "$build_dir/smoke" "$build_dir/build-smoke.log"

after_build="$first_run_dir/snapshots/after-build"
sms_snapshot_mods "$game_dir" "$after_build" || refuse "could not snapshot $game_dir/Mods after the builds"
if ! cmp -s "$mods_baseline/mods-top.txt" "$after_build/mods-top.txt" ||
    ! cmp -s "$mods_baseline/mods-eef.txt" "$after_build/mods-eef.txt"; then
    echo "error: DIFFERENCE: the builds changed $game_dir/Mods (deploy was not disabled?):" >&2
    diff -u "$mods_baseline/mods-top.txt" "$after_build/mods-top.txt" >&2 || true
    diff -u "$mods_baseline/mods-eef.txt" "$after_build/mods-eef.txt" >&2 || true
    exit 1
fi
[[ -z "$build_failed" ]] || refuse "$build_failed"
[[ -f "$build_dir/mod/EideeEasyFishing.dll" ]] || refuse "the mod build produced no EideeEasyFishing.dll"
[[ -f "$build_dir/smoke/EideeEasyFishing.SmokeTest.dll" ]] || refuse "the smoke build produced no EideeEasyFishing.SmokeTest.dll"

game_dir_win="$(wslpath -w "$game_dir")" || refuse "wslpath could not convert $game_dir"
ps_quote() {
    printf "'%s'" "${1//\'/\'\'}"
}

# ---------------------------------------------------------------------------
# Restore trap
# ---------------------------------------------------------------------------
armed="no"
current_run_dir=""
interrupted="no"

# Finishes the armed session: kills the owned process if it still runs (PID
# and creation time re-checked), collects, restores and compares. Prints the
# comparison first. Sets finish_code to the minimum exit code the session's
# safety outcome implies (0, 1 or 3), finish_note to a one-line description,
# and finish_safe to no when anything is not restored and equal.
finish_session() {
    local pid ctime rc state
    finish_code=0
    finish_note="OK"
    finish_safe="yes"
    pid="$(sms_journal_get "$journal" pid)"
    ctime="$(sms_journal_get "$journal" ctime)"
    if [[ -n "$pid" && "$(sms_pid_listed "$pid")" != "absent" ]]; then
        echo "Killing the game process this script launched (PID $pid, checked by its creation time)."
        if ! sms_kill_owned "$pid" "$ctime"; then
            {
                echo "Safety comparison: DIFFERENCES FOUND"
                echo "  - owned process $pid may still be running (the kill failed or it did not exit); nothing was restored"
            } >"$current_run_dir/comparison.txt"
            print_comparison "$current_run_dir"
            echo "error: PID $pid is not confirmed gone; nothing was restored. Close the game, then run: $restore_command" >&2
            finish_code=3
            finish_note="DIFFERENCES: owned process not confirmed gone; restore pending"
            finish_safe="no"
            armed="no"
            return 0
        fi
    fi
    set +e
    sms_finish_from_journal "$journal"
    rc=$?
    set -e
    armed="no"
    print_comparison "$current_run_dir"
    [[ "$rc" == 0 ]] || finish_safe="no"
    case "$rc" in
        0) ;;
        1)
            finish_code=1
            finish_note="DIFFERENCES (see comparison.txt)"
            echo "warning: the journal $journal is kept until the differences are reviewed." >&2
            print_pending_restore "$current_run_dir"
            ;;
        12)
            echo "warning: the settings and ErrorLogs restore was SKIPPED because another Stardew Valley or SMAPI process is running." >&2
            print_pending_restore "$current_run_dir"
            finish_code=1
            finish_note="restore SKIPPED (another game process running)"
            ;;
        10 | 11)
            echo "error: could not confirm that the game process is gone; nothing was restored. Run: $restore_command" >&2
            finish_code=3
            finish_note="owned process not confirmed gone; restore pending"
            ;;
        *)
            echo "error: the restore failed; the journal and backups are kept. Run: $restore_command" >&2
            finish_code=1
            finish_note="restore FAILED"
            ;;
    esac
}

on_exit() {
    local rc=$?
    trap - EXIT INT TERM HUP
    if [[ "$armed" == "yes" ]]; then
        echo "Restoring after an early exit (run $(basename -- "$current_run_dir")) ..." >&2
        finish_session || true
        (( finish_code > rc )) && rc=$finish_code
    fi
    if [[ "$interrupted" == "yes" ]] && (( rc < 3 )); then
        rc=3
    fi
    exit "$rc"
}
trap on_exit EXIT
trap 'interrupted="yes"; exit 3' INT TERM HUP

# ---------------------------------------------------------------------------
# Sessions
# ---------------------------------------------------------------------------
worst=0
results=()
safety_problems=()
stop_sessions="no"

# Prints the session's i18n_keys_complete line, records it for the profile
# comparison, and raises the session's exit code (run_session's local "code")
# to 1 on a FAIL.
report_i18n_check() {
    echo "  i18n_keys_complete $i18n_status: $i18n_summary"
    printf 'i18n_keys_complete %s\n' "$i18n_status" >"$run_dir/launcher-checks.txt"
    if [[ "$i18n_status" == "FAIL" ]] && (( code < 1 )); then
        code=1
    fi
}

# Prints the SMAPI-* files in ErrorLogs that the current run wrote: new ones
# and pre-run ones that now differ from their backups.
run_smapi_logs() {
    local run_dir="$1" f name
    for f in "$data_dir"/ErrorLogs/SMAPI-*; do
        [[ -f "$f" ]] || continue
        name="$(basename -- "$f")"
        if [[ ! -f "$run_dir/backup/errorlogs/$name" ]] || ! cmp -s -- "$f" "$run_dir/backup/errorlogs/$name"; then
            printf '%s\n' "$f"
        fi
    done
}

# The rest of a --selftest-inactive session after the launch (uses run_session's
# locals): waits for the inactive line, kills, restores, compares, reports.
run_inactive_selftest() {
    local seen="false" lines=0 killed="no" logs
    outcome=""
    while true; do
        state="$(sms_pid_listed "$pid")"
        logs="$(run_smapi_logs "$run_dir")"
        if [[ -n "$logs" ]] && xargs -d '\n' grep -aqF 'EEF smoke test inactive' -- <<<"$logs" 2>/dev/null; then
            outcome="inactive-line-seen"
            break
        fi
        if [[ "$state" == "absent" ]]; then
            outcome="exited"
            break
        fi
        if (( SECONDS - started >= startup_sec )); then
            outcome="startup-timeout"
            break
        fi
        sleep 1
    done
    echo "[+$((SECONDS - started))s] $outcome"
    [[ "$(sms_pid_listed "$pid")" != "absent" ]] && killed="yes"

    finish_session

    if compgen -G "$run_dir/errorlogs/SMAPI-*" >/dev/null; then
        grep -aqF 'EEF smoke test inactive' "$run_dir"/errorlogs/SMAPI-* && seen="true"
        lines="$(cat "$run_dir"/errorlogs/SMAPI-* | grep -acF '[EEF Smoke]' || true)"
        grep -ahF '[EEF Smoke]' "$run_dir"/errorlogs/SMAPI-* >"$run_dir/smoke-lines.txt" || true
    fi
    local report="selftest-inactive: inactive line seen=$seen, smoke lines=$lines"
    echo "  $report"
    if [[ "$seen" == "true" && "$lines" == 0 ]]; then
        code=3
        [[ "$killed" == "yes" ]] || report+=" (the game exited by itself)"
    else
        code=1
    fi
    report_i18n_check
    (( finish_code > code )) && code=$finish_code
    session_code=$code
    session_line="outcome $outcome; safety: $finish_note; $report; i18n_keys_complete $i18n_status"
}

run_session() {
    # $1 index
    local idx="$1" run_id="${run_ids[$1]}" checks="${session_checks[$1]}" config="${session_configs[$1]}"
    local run_dir="$runs_dir/${run_ids[$1]}" launch_args launched pid ctime out_dir started ready_at outcome state code eval_out
    session_code=0
    session_line=""
    session_guard_failed="no"
    finish_safe="yes"
    mkdir -p -- "$run_dir"
    current_run_dir="$run_dir"
    {
        echo "run_id=$run_id"
        echo "checks=$checks"
        echo "config=${config:-none}"
        echo "mod_checkout=$mod_checkout"
        echo "mod_head=$(git -C "$mod_checkout" rev-parse HEAD 2>/dev/null || echo unknown)"
        echo "selftest_guard_fail=$selftest_guard_fail"
        echo "lang=${lang:-current}"
        echo "profile=${profile:-none}"
    } >"$run_dir/session.txt"
    if [[ "$selftest_inactive" != "yes" ]]; then
        printf '%s\n' "${session_expected[$idx]}" >"$run_dir/expected-checks.txt"
    fi
    echo
    echo "== Session $((idx + 1))/${#run_ids[@]}: run $run_id, checks $checks${config:+, config $config}"

    local reason
    if reason="$(any_game_running)"; then
        session_code=2
        session_line="refused: $reason"
        return 0
    fi
    if ! sms_backup_session "$data_dir" "$run_dir"; then
        session_code=2
        session_line="refused: the backup into $run_dir failed (nothing was changed, nothing to restore)"
        return 0
    fi
    if ! sms_journal_create "$journal" "$run_id" "$run_dir" "$data_dir" "$game_dir" "$mods_baseline"; then
        rm -f -- "$journal.tmp" "$journal" 2>/dev/null || true
        session_code=2
        session_line="refused: could not write the journal $journal"
        return 0
    fi
    armed="yes"

    if ! sms_install "$game_dir" "$build_dir/mod" "$mod_project_dir" "$build_dir/smoke" "$smoke_project_dir" "$config"; then
        finish_session
        session_code=$(( finish_code > 2 ? finish_code : 2 ))
        session_line="refused: install into Mods-smoke failed; safety: $finish_note"
        return 0
    fi

    # Immediately before launch.
    if reason="$(any_game_running)"; then
        finish_session
        session_code=$(( finish_code > 2 ? finish_code : 2 ))
        session_line="refused before launch: $reason; safety: $finish_note"
        return 0
    fi

    launch_args="--mods-path Mods-smoke --no-terminal --eef-smoke-run $checks --eef-smoke-run-id $run_id"
    [[ "$selftest_inactive" == "yes" ]] && launch_args="--mods-path Mods-smoke --no-terminal"
    [[ "$selftest_guard_fail" == "yes" ]] && launch_args+=" --eef-smoke-selftest-guard-fail"
    [[ -n "$lang" ]] && launch_args+=" --eef-smoke-lang $lang"
    echo "Launching StardewModdingAPI.exe $launch_args"
    started=$SECONDS
    launched="$(powershell.exe -NoProfile -NonInteractive -Command \
        "[Console]::OutputEncoding = [Text.Encoding]::UTF8; \$p = Start-Process -FilePath $(ps_quote "$game_dir_win\\StardewModdingAPI.exe") -WorkingDirectory $(ps_quote "$game_dir_win") -ArgumentList $(ps_quote "$launch_args") -PassThru; '' + \$p.Id + ' ' + \$p.StartTime.ToFileTimeUtc()" \
        9>&- </dev/null 2>"$run_dir/launch-stderr.txt" | tr -d '\r' | tail -n 1)" || true
    if [[ "$launched" =~ ^([0-9]+)\ ([0-9]+)$ ]]; then
        pid="${BASH_REMATCH[1]}"
        ctime="${BASH_REMATCH[2]}"
    elif [[ "$launched" =~ ^([0-9]+) ]]; then
        # The PID without a creation time: recorded, but never killed on its own.
        pid="${BASH_REMATCH[1]}"
        ctime=""
        echo "warning: no creation time for PID $pid; it cannot be killed by this script." >&2
    else
        echo "error: could not launch SMAPI (powershell.exe printed: $launched; stderr in $run_dir/launch-stderr.txt)" >&2
        finish_session
        session_code=$(( finish_code > 3 ? finish_code : 3 ))
        session_line="launch failed; safety: $finish_note"
        return 0
    fi
    if ! sms_journal_record_process "$journal" "$pid" "$ctime"; then
        echo "error: could not record PID $pid in $journal; killing it." >&2
        sms_kill_owned "$pid" "$ctime" || echo "error: PID $pid did not exit; close the game by hand." >&2
        finish_session
        session_code=$(( finish_code > 3 ? finish_code : 3 ))
        session_line="could not record the PID; safety: $finish_note"
        return 0
    fi
    echo "Launched SMAPI, Windows PID $pid (created $ctime)"

    if [[ "$selftest_inactive" == "yes" ]]; then
        run_inactive_selftest
        return 0
    fi

    # Polling: a PID that tasklist no longer lists has exited. Acting on a
    # listed PID (the kill) re-checks the creation time in finish_session.
    out_dir="$game_dir/Mods-smoke/EideeEasyFishing.SmokeTest/out/$run_id"
    ready_at=""
    outcome=""
    while true; do
        state="$(sms_pid_listed "$pid")"
        if [[ -z "$ready_at" && -f "$out_dir/ready" ]]; then
            ready_at=$SECONDS
            echo "[+$((SECONDS - started))s] world ready"
        fi
        if [[ "$state" == "absent" ]]; then
            outcome="exited"
            break
        fi
        if [[ -z "$ready_at" ]] && (( SECONDS - started >= startup_sec )); then
            outcome="startup-timeout"
            break
        fi
        if [[ -n "$ready_at" ]] && (( SECONDS - ready_at >= deadline_sec )); then
            outcome="deadline"
            break
        fi
        sleep 1
    done
    echo "[+$((SECONDS - started))s] $outcome"
    case "$outcome" in
        startup-timeout) echo "error: no world-ready marker within ${startup_sec}s; killing PID $pid." >&2 ;;
        deadline) echo "error: the run passed the ${deadline_sec}s deadline after world ready; killing PID $pid." >&2 ;;
    esac

    finish_session

    if compgen -G "$run_dir/errorlogs/SMAPI-*" >/dev/null; then
        grep -ah '\[EEF Smoke\]' "$run_dir"/errorlogs/SMAPI-* >"$run_dir/smoke-lines.txt" 2>/dev/null || true
    fi
    set +e
    eval_out="$(sms_evaluate_summary "$run_dir/out/summary.json" "$run_id" "$run_dir/expected-checks.txt")"
    code=$?
    set -e
    if compgen -G "$run_dir/errorlogs/SMAPI-crash.txt*" >/dev/null; then
        eval_out+=$'\n'"the run wrote SMAPI-crash.txt (copied into $run_dir/errorlogs)"
        code=3
    fi
    printf '%s\n' "$eval_out" | sed 's/^/  /'
    if [[ -f "$run_dir/out/summary.json" ]] &&
        jq -e '.complete != true and ((.reason // "") | tostring | startswith("harness_guards:"))' "$run_dir/out/summary.json" >/dev/null 2>&1; then
        session_guard_failed="yes"
    fi
    report_i18n_check
    local profile_note=""
    if [[ -n "$profile" ]]; then
        if [[ -f "$run_dir/out/summary.json" ]] && jq -e 'type == "object"' "$run_dir/out/summary.json" >/dev/null 2>&1; then
            if sms_compare_profile "$run_dir/out/summary.json" "$profile" "$run_dir/expected-checks.txt" "$run_dir/launcher-checks.txt" "$lang" >"$run_dir/profile-comparison.txt"; then
                :
            else
                (( code < 1 )) && code=1
            fi
            echo "  Profile $(basename -- "$profile"):"
            sed 's/^/    /' "$run_dir/profile-comparison.txt"
            profile_note="; $(tail -n 1 "$run_dir/profile-comparison.txt")"
        else
            echo "profile: not compared (no readable summary.json)" >"$run_dir/profile-comparison.txt"
            profile_note="; profile: not compared (no readable summary.json)"
        fi
    fi
    [[ "$outcome" == "exited" ]] || code=3
    (( finish_code > code )) && code=$finish_code
    session_code=$code
    session_line="outcome $outcome; safety: $finish_note; $(tail -n 1 <<<"$eval_out"); i18n_keys_complete $i18n_status$profile_note"
}

for i in "${!run_ids[@]}"; do
    if [[ "$stop_sessions" == "yes" ]]; then
        results+=("${run_ids[$i]}: not run (an earlier session stopped the run)")
        continue
    fi
    run_session "$i"
    run_dir="$runs_dir/${run_ids[$i]}"
    mkdir -p -- "$run_dir"
    {
        echo "run_id=${run_ids[$i]}"
        echo "checks=${session_checks[$i]}"
        echo "config=${session_configs[$i]:-none}"
        echo "exit_code=$session_code"
        echo "result=$session_line"
        echo "i18n_keys_complete=$i18n_status: $i18n_summary"
        if [[ -f "$run_dir/out/summary.json" ]]; then
            jq -r '"summary: complete=\(.complete) checks=\((.checks // []) | length) failed=\([(.checks // [])[] | select(.status == "FAIL") | .id] | join(",")) refused=\((.refused // []) | join(","))"' \
                "$run_dir/out/summary.json" 2>/dev/null || echo "summary: unreadable"
        fi
    } >"$run_dir/result.txt"
    results+=("${run_ids[$i]}: exit $session_code - $session_line")
    if [[ "$finish_safe" != "yes" ]]; then
        safety_problems+=("${run_ids[$i]}: $session_line")
    fi
    (( session_code > worst )) && worst=$session_code
    # A refusal, a safety problem or a failed guard verification stops the
    # remaining sessions.
    if (( session_code == 2 )) || [[ "$finish_safe" != "yes" || "$session_guard_failed" == "yes" ]]; then
        stop_sessions="yes"
    fi
done

trap - EXIT
trap - INT TERM HUP

protected=("${run_ids[@]}")
if [[ -e "$journal" ]]; then
    j_run_dir="$(sms_journal_get "$journal" run_dir)"
    [[ "$(dirname -- "$j_run_dir")" == "$runs_dir" ]] && protected+=("$(basename -- "$j_run_dir")")
fi
sms_prune_runs "$runs_dir" 5 "${protected[@]}" || echo "warning: could not delete some older run directories in $runs_dir" >&2

echo
echo "== Results (exit $worst)"
if (( ${#safety_problems[@]} > 0 )); then
    echo "SAFETY PROBLEMS (see comparison.txt in each run directory):"
    printf '  %s\n' "${safety_problems[@]}"
fi
printf '%s\n' "${results[@]}"
exit "$worst"
