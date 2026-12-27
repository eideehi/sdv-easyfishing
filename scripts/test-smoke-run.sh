#!/usr/bin/env bash
#
# Offline tests for scripts/smoke-run.sh and scripts/lib/smoke-safety.sh.
#
# Everything runs inside one temporary folder: a fixture game folder (its path
# has a space), a fixture StardewValley data folder, a fixture smoke/runs, a
# lock and journal folder, a scratch clone of this repository, and stub programs
# (tasklist.exe, taskkill.exe, powershell.exe, cmd.exe, wslpath, dotnet)
# placed first in PATH. The stub powershell.exe validates the launch command
# and starts a fake game process, with a fixed Windows PID and creation time,
# that writes what the smoke mod and SMAPI would. Before every launcher run the
# test checks that each override and stub points inside the temporary folder,
# and aborts otherwise. Nothing launches the game, and no real game, settings,
# saves or smoke/runs folder is written.
#
# Usage: scripts/test-smoke-run.sh
#
set -euo pipefail

script_dir="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" &>/dev/null && pwd)"
repo_root="$(cd -- "$script_dir/.." &>/dev/null && pwd)"
launcher="$script_dir/smoke-run.sh"
real_game_dir="${SDV_GAME_DIR:-}"
# Only the fixture game folder is ever passed to the launcher.
unset SDV_GAME_DIR EEF_SMOKE_TEST_RUNS_DIR EEF_SMOKE_TEST_STARDEW_DATA_DIR EEF_SMOKE_TEST_STATE_DIR

tmp_root="$(realpath -e -- "$(mktemp -d)")"
stub_bin="$tmp_root/bin"
stub_state="$tmp_root/state"
checkout="$tmp_root/checkout"
state_dir="$tmp_root/state dir"
mkdir -p -- "$stub_bin" "$stub_state/procs" "$stub_state/ctime" "$stub_state/linux"

# The fixed identity the stub gives the launched game.
GAME_PID=424242
GAME_CTIME=133777777777777777

cleanup() {
    local f
    for f in "$stub_state"/linux/*; do
        [[ -e "$f" ]] || continue
        kill -TERM "$(cat -- "$f")" 2>/dev/null || true
    done
    chmod -R u+rwx "$tmp_root" 2>/dev/null || true
    rm -rf -- "$tmp_root"
}
trap cleanup EXIT

passes=0
failures=0
current=""

begin() {
    current="$1"
    rm -f -- "$tmp_root/last.out"
}
ok() {
    passes=$((passes + 1))
    echo "PASS $current"
}
bad() {
    failures=$((failures + 1))
    echo "FAIL $current: $*"
    if [[ -f "$tmp_root/last.out" ]]; then
        sed 's/^/    | /' "$tmp_root/last.out" | tail -n 40
    fi
}
abort() {
    echo "ABORT: $*" >&2
    exit 1
}

# ---------------------------------------------------------------------------
# Stubs
# ---------------------------------------------------------------------------
cat >"$stub_bin/tasklist.exe" <<'EOF'
#!/usr/bin/env bash
[[ -e "$STUB_STATE/tasklist-fail" ]] && exit 1
printf '"System Idle Process","0","Services","0","8 K"\r\n'
printf '"System","4","Services","0","144 K"\r\n'
for f in "$STUB_STATE"/procs/*; do
    [[ -f "$f" ]] && cat -- "$f"
done
exit 0
EOF

# The launcher must not use taskkill.exe for the owned process; the stub only logs.
cat >"$stub_bin/taskkill.exe" <<'EOF'
#!/usr/bin/env bash
echo "$*" >>"$STUB_STATE/taskkill.log"
exit 1
EOF

# Answers the launcher's PowerShell commands: Start-Process (validated), the
# held-handle kill (PID and creation time validated; kill-fail makes it fail and
# leaves the process), Get-Process creation time, and the ApplicationData
# folder (must not be asked in the tests, which use the data folder override).
cat >"$stub_bin/powershell.exe" <<'EOF'
#!/usr/bin/env bash
printf '%s\n' "$*" >>"$STUB_STATE/powershell.log"
cmd="$*"
[[ "$cmd" == *"[Console]::OutputEncoding = [Text.Encoding]::UTF8;"* ]] || { echo "no UTF-8 output setting" >&2; exit 1; }
if [[ "$cmd" == *"Start-Process"* ]]; then
    exe="-FilePath 'W:\\fixture dir\\Stardew Valley\\StardewModdingAPI.exe'"
    wd="-WorkingDirectory 'W:\\fixture dir\\Stardew Valley'"
    [[ "$cmd" == *"$exe"* ]] || { echo "unexpected -FilePath: $cmd" >&2; exit 1; }
    [[ "$cmd" == *"$wd"* ]] || { echo "unexpected -WorkingDirectory: $cmd" >&2; exit 1; }
    if [[ "$cmd" == *"-ArgumentList '--mods-path Mods-smoke --no-terminal' -PassThru"* ]]; then
        # A launch without the smoke flags (--selftest-inactive).
        checks=""
        run_id=""
    else
        [[ "$cmd" =~ -ArgumentList\ \'--mods-path\ Mods-smoke\ --no-terminal\ --eef-smoke-run\ ([A-Za-z0-9_,-]+)\ --eef-smoke-run-id\ ([A-Za-z0-9._-]+)(\ --eef-smoke-selftest-guard-fail)?(\ --eef-smoke-lang\ (en|ja|zh))?\'\ -PassThru ]] ||
            { echo "unexpected -ArgumentList: $cmd" >&2; exit 1; }
        checks="${BASH_REMATCH[1]}"
        run_id="${BASH_REMATCH[2]}"
    fi
    WINPID="$STUB_GAME_PID" nohup bash "$STUB_STATE/fake-game.sh" "$run_id" "$checks" >>"$STUB_STATE/fake-game.log" 2>&1 </dev/null &
    printf '%s\n' "$!" >"$STUB_STATE/linux/$STUB_GAME_PID"
    printf '%s\n' "$STUB_GAME_CTIME" >"$STUB_STATE/ctime/$STUB_GAME_PID"
    printf '"StardewModdingAPI.exe","%s","Console","1","100,000 K"\r\n' "$STUB_GAME_PID" >"$STUB_STATE/procs/$STUB_GAME_PID"
    printf '%s %s\r\n' "$STUB_GAME_PID" "$STUB_GAME_CTIME"
elif [[ "$cmd" == *".Kill()"* ]]; then
    [[ "$cmd" =~ Get-Process\ -Id\ ([0-9]+)\  ]] || { echo "kill without a PID" >&2; exit 1; }
    pid="${BASH_REMATCH[1]}"
    [[ "$cmd" =~ -ne\ \[long\]([0-9]+)\) ]] || { echo "kill without a creation time" >&2; exit 1; }
    ct="${BASH_REMATCH[1]}"
    [[ "$cmd" == *'$null = $p.Handle;'* ]] || { echo "kill without a held handle" >&2; exit 1; }
    if [[ ! -f "$STUB_STATE/procs/$pid" ]]; then
        printf 'GONE\r\n'
    elif [[ "$(cat -- "$STUB_STATE/ctime/$pid" 2>/dev/null)" != "$ct" ]]; then
        printf 'MISMATCH\r\n'
    elif [[ -e "$STUB_STATE/kill-fail" ]]; then
        printf 'KILLFAILED\r\n'
    else
        echo "$pid $ct" >>"$STUB_STATE/kill.log"
        if [[ -f "$STUB_STATE/linux/$pid" ]]; then
            kill -TERM "$(cat -- "$STUB_STATE/linux/$pid")" 2>/dev/null || true
        fi
        rm -f -- "$STUB_STATE/procs/$pid" "$STUB_STATE/ctime/$pid" "$STUB_STATE/linux/$pid"
        printf 'KILLED\r\n'
    fi
elif [[ "$cmd" =~ Get-Process\ -Id\ ([0-9]+)\  ]]; then
    pid="${BASH_REMATCH[1]}"
    if [[ -f "$STUB_STATE/procs/$pid" && -f "$STUB_STATE/ctime/$pid" ]]; then
        printf 'START %s\r\n' "$(cat -- "$STUB_STATE/ctime/$pid")"
    else
        printf 'NONE\r\n'
    fi
else
    echo "unexpected PowerShell command" >&2
    exit 1
fi
EOF

cat >"$stub_bin/cmd.exe" <<'EOF'
#!/usr/bin/env bash
echo "$*" >>"$STUB_STATE/cmd.log"
exit 1
EOF

cat >"$stub_bin/wslpath" <<'EOF'
#!/usr/bin/env bash
echo "$*" >>"$STUB_STATE/wslpath.log"
[[ "$1" == "-w" ]] || exit 1
printf 'W:\\fixture dir\\Stardew Valley\n'
EOF

cat >"$stub_bin/dotnet" <<'EOF'
#!/usr/bin/env bash
printf '%s\n' "$*" >>"$STUB_STATE/dotnet.log"
# A build that inherits the launcher's lock descriptor could keep the lock alive.
[[ -e "/proc/$$/fd/9" ]] && echo "FD9_OPEN" >>"$STUB_STATE/dotnet.log"
mode="${STUB_DOTNET_MODE:-ok}"
[[ "$mode" == "fail" ]] && { echo "stub build failure"; exit 1; }
out=""
proj=""
for a in "$@"; do
    case "$a" in
        -p:OutputPath=*) out="${a#-p:OutputPath=}" ;;
        *.csproj | *.sln) proj="$a" ;;
    esac
done
[[ -n "$out" && -n "$proj" ]] || { echo "stub: missing OutputPath or project"; exit 1; }
mkdir -p -- "$out"
if [[ "$proj" == *.sln ]]; then
    printf 'smoke dll\n' >"$out/EideeEasyFishing.SmokeTest.dll"
    printf 'smoke pdb\n' >"$out/EideeEasyFishing.SmokeTest.pdb"
    if [[ "$mode" == "lock-backup" ]]; then
        # <run dir>/build/smoke/ -> <run dir>/backup, made unwritable.
        run_dir="$(cd -- "$out/../.." && pwd)"
        mkdir -p -- "$run_dir/backup"
        chmod 555 "$run_dir/backup"
    fi
else
    if [[ "$mode" == "deploy-fail" ]]; then
        printf 'deployed\n' >"$STUB_GAME_DIR/Mods/EideeEasyFishing/EideeEasyFishing.dll"
        echo "stub build failure after a deploy"
        exit 1
    fi
    printf 'mod dll\n' >"$out/EideeEasyFishing.dll"
    printf 'mod pdb\n' >"$out/EideeEasyFishing.pdb"
fi
echo "stub build ok"
EOF

# The fake game: what SMAPI and the smoke mod would write, by STUB_GAME_MODE
# (or STUB_GAME_MODE_SELFTEST for a session whose checks are "selftest").
cat >"$stub_state/fake-game.sh" <<'EOF'
#!/usr/bin/env bash
run_id="$1"
checks="$2"
mode="${STUB_GAME_MODE:-pass}"
if [[ "$checks" == "selftest" && -n "${STUB_GAME_MODE_SELFTEST:-}" ]]; then
    mode="$STUB_GAME_MODE_SELFTEST"
fi
out="$STUB_GAME_DIR/Mods-smoke/EideeEasyFishing.SmokeTest/out/$run_id"
logs="$STUB_DATA_DIR/ErrorLogs"
if [[ -z "$run_id" ]]; then
    # No smoke flags: SMAPI's log gets the smoke mod's inactive line (or, in
    # mode inactive-smoke, a stray smoke line too); the game stays open.
    mkdir -p -- "$logs"
    rm -f -- "$logs"/SMAPI-*
    {
        echo "[SMAPI] Loading mods..."
        if [[ "$mode" != "inactive-noline" ]]; then
            echo "[Eidee Easy Fishing Smoke Test] EEF smoke test inactive: --eef-smoke-run is not on the command line."
        fi
        if [[ "$mode" == "inactive-smoke" ]]; then
            echo "[Eidee Easy Fishing Smoke Test] [EEF Smoke] PASS harness_guards_active: should not run"
        fi
    } >"$logs/SMAPI-latest.txt"
    printf 'rewritten by the fake game\n' >>"$STUB_DATA_DIR/startup_preferences"
    exec sleep 600
fi
mkdir -p -- "$out" "$logs"
# SMAPI purges its old logs and writes a new one; the title screen rewrites startup_preferences.
rm -f -- "$logs"/SMAPI-*
printf '[EEF Smoke] fake log for %s (%s)\n' "$run_id" "$checks" >"$logs/SMAPI-latest.txt"
printf 'rewritten by the fake game\n' >>"$STUB_DATA_DIR/startup_preferences"
# One entry for every check the launcher expects for this run (its own
# expected-checks.txt): harness_guards_active gets status $3, the others PASS,
# then STUB_STATUS_OVERRIDES ("id=STATUS,...") applies. Mode "omit" writes only
# harness_guards_active.
summary() {
    # $1 complete (JSON), $2 reason, $3 status of harness_guards_active
    local expected="$EEF_SMOKE_TEST_RUNS_DIR/$run_id/expected-checks.txt" rows="" id status pair
    local -A override=()
    IFS=',' read -r -a pairs <<<"${STUB_STATUS_OVERRIDES:-}"
    for pair in "${pairs[@]}"; do
        [[ "$pair" == *=* ]] && override[${pair%%=*}]="${pair#*=}"
    done
    while read -r kind id; do
        [[ "$kind" == "check" ]] || continue
        [[ "$mode" == "omit" && "$id" != "harness_guards_active" ]] && continue
        status=PASS
        [[ "$id" == "harness_guards_active" ]] && status="$3"
        [[ -n "${override[$id]:-}" ]] && status="${override[$id]}"
        rows+="$id"$'\t'"$status"$'\n'
    done <"$expected"
    printf '%s' "$rows" | jq -R -s --arg id "$run_id" --argjson complete "$1" --arg reason "$2" \
        --argjson refused "$(awk '$1 == "refused" { print $2 }' "$expected" | jq -R -s 'split("\n") | map(select(length > 0))')" \
        '{runId: $id, complete: $complete, reason: (if $reason == "" then null else $reason end),
          worldReadyMs: 1000, totalMs: 2000, guards: {},
          checks: (split("\n") | map(select(length > 0) | split("\t")
                   | {id: .[0], status: .[1], message: "fake", durationMs: 1, windowState: "minimized"})),
          refused: $refused}' >"$out/summary.json.tmp"
    mv "$out/summary.json.tmp" "$out/summary.json"
}
case "$mode" in
    nostart)
        exec sleep 600
        ;;
    hang)
        : >"$out/ready"
        exec sleep 600
        ;;
esac
: >"$out/ready"
printf '[EEF Smoke] SUMMARY fake\n' >>"$logs/SMAPI-latest.txt"
case "$mode" in
    pass) summary true "" PASS ;;
    omit) summary true "" PASS ;;
    fail) summary true "" FAIL ;;
    incomplete) summary false "harness_error: boom" FAIL ;;
    stringcomplete) summary '"true"' "" PASS ;;
    badstatus) summary true "" OK ;;
    guards) summary false "harness_guards: guard verification failed" FAIL ;;
    crash) printf 'crash\n' >"$logs/SMAPI-crash.txt" ;;
    crashlog)
        printf 'crash\n' >"$logs/SMAPI-crash.txt"
        summary true "" PASS
        ;;
    settings)
        printf 'created by the run\n' >"$STUB_DATA_DIR/default_options"
        summary true "" PASS
        ;;
    otherlog)
        printf 'not smapi\n' >"$logs/other-tool.txt"
        summary true "" PASS
        ;;
    save)
        printf 'stray\n' >"$STUB_DATA_DIR/Saves/Farm_1/Farm_1_STRAY"
        summary true "" PASS
        ;;
    foreign)
        printf '"Stardew Valley.exe","99999","Console","1","100 K"\r\n' >"$STUB_STATE/procs/99999"
        summary true "" PASS
        ;;
esac
rm -f -- "$STUB_STATE/procs/$WINPID" "$STUB_STATE/ctime/$WINPID" "$STUB_STATE/linux/$WINPID"
EOF
chmod +x "$stub_bin"/* "$stub_state/fake-game.sh"

export PATH="$stub_bin:$PATH"
export STUB_STATE="$stub_state" STUB_GAME_PID="$GAME_PID" STUB_GAME_CTIME="$GAME_CTIME"

# ---------------------------------------------------------------------------
# Fixtures
# ---------------------------------------------------------------------------
game="$tmp_root/fixture dir/Stardew Valley"
data="$tmp_root/appdata/StardewValley"
runs="$tmp_root/runs"

make_fixture() {
    chmod -R u+rwx "$tmp_root/fixture dir" "$tmp_root/appdata" "$runs" 2>/dev/null || true
    rm -rf -- "$tmp_root/fixture dir" "$tmp_root/appdata" "$tmp_root/data-orig" "$runs" "$tmp_root/runs-other" "$state_dir" \
        "$stub_state"/procs/* "$stub_state"/ctime/* "$stub_state"/linux/* \
        "$stub_state"/*.log "$stub_state/tasklist-fail" "$stub_state/kill-fail"
    mkdir -p -- "$game/Mods/EideeEasyFishing/i18n" "$game/Mods/OtherMod" \
        "$game/Mods-smoke/EideeEasyFishing" "$game/Mods-smoke/EideeEasyFishing.SmokeTest" \
        "$data/Saves/Farm_1" "$data/ErrorLogs" "$runs"
    printf 'exe\n' >"$game/StardewModdingAPI.exe"
    printf 'installed dll\n' >"$game/Mods/EideeEasyFishing/EideeEasyFishing.dll"
    printf '{"AutoRecast":true}\n' >"$game/Mods/EideeEasyFishing/config.json"
    printf '{}\n' >"$game/Mods/EideeEasyFishing/i18n/default.json"
    printf '{}\n' >"$game/Mods/OtherMod/manifest.json"
    printf '{"CheckForUpdates":false,"ListenForConsoleInput":false}\n' >"$game/Mods-smoke/SMAPI-config.json"
    printf 'old\n' >"$game/Mods-smoke/EideeEasyFishing/EideeEasyFishing.dll"
    printf '{"Old":true}\n' >"$game/Mods-smoke/EideeEasyFishing/config.json"
    printf 'old\n' >"$game/Mods-smoke/EideeEasyFishing.SmokeTest/old-build.dll"
    printf '<Farmer>abc</Farmer>\n' >"$data/Saves/Farm_1/Farm_1"
    printf '<SaveGameInfo/>\n' >"$data/Saves/Farm_1/SaveGameInfo"
    printf 'cloud\n' >"$data/Saves/steam_autocloud.vdf"
    printf 'languageCode=ja\n' >"$data/startup_preferences"
    printf 'options\n' >"$data/default_options"
    printf 'user smapi log\n' >"$data/ErrorLogs/SMAPI-latest.txt"
    printf 'user game log\n' >"$data/ErrorLogs/game-log.txt"
    cp -r -- "$data" "$tmp_root/data-orig"
}

# Aborts unless every path the launcher will use is inside the temporary folder
# and every Windows or build program resolves to a stub.
guard_paths() {
    local name path real tool
    for name in SDV_GAME_DIR EEF_SMOKE_TEST_RUNS_DIR EEF_SMOKE_TEST_STARDEW_DATA_DIR EEF_SMOKE_TEST_STATE_DIR STUB_GAME_DIR STUB_DATA_DIR CHECKOUT; do
        path="${!name:-}"
        [[ -n "$path" ]] || continue
        real="$(realpath -m -- "$path")"
        [[ "$real" == "$tmp_root/"* ]] || abort "$name points outside the test folder: $path"
    done
    [[ -n "${EEF_SMOKE_TEST_STATE_DIR:-}" ]] || abort "EEF_SMOKE_TEST_STATE_DIR is not set"
    [[ -n "${EEF_SMOKE_TEST_RUNS_DIR:-}" ]] || abort "EEF_SMOKE_TEST_RUNS_DIR is not set"
    [[ -n "${EEF_SMOKE_TEST_STARDEW_DATA_DIR:-}" ]] || abort "EEF_SMOKE_TEST_STARDEW_DATA_DIR is not set"
    for tool in tasklist.exe taskkill.exe powershell.exe cmd.exe wslpath dotnet; do
        [[ "$(command -v "$tool")" == "$stub_bin/$tool" ]] || abort "$tool does not resolve to the stub"
    done
    if [[ -n "$real_game_dir" && -e "$real_game_dir" ]]; then
        real="$(realpath -e -- "$real_game_dir")"
        [[ "$tmp_root" != "$real"* ]] || abort "the test folder is inside the real game folder"
    fi
}

# Runs a launcher against the fixtures. $1: "set" or "unset" for SDV_GAME_DIR;
# the rest are launcher arguments. LAUNCHER, RUNS_FOR_LAUNCH and
# GAME_FOR_LAUNCH (optional) select another launcher copy, runs folder or
# spelling of the game folder. Output goes to last.out; returns its exit code.
launch() {
    local game_mode="$1"
    shift
    local -a envs=(
        "EEF_SMOKE_TEST_RUNS_DIR=${RUNS_FOR_LAUNCH:-$runs}"
        "EEF_SMOKE_TEST_STARDEW_DATA_DIR=$data"
        "EEF_SMOKE_TEST_STATE_DIR=$state_dir"
        "STUB_GAME_DIR=$game"
        "STUB_DATA_DIR=$data"
        "CHECKOUT=$checkout"
    )
    [[ "$game_mode" == "set" ]] && envs+=("SDV_GAME_DIR=${GAME_FOR_LAUNCH:-$game}")
    (
        unset SDV_GAME_DIR
        export "${envs[@]}"
        guard_paths
        "${LAUNCHER:-$launcher}" "$@"
    ) >"$tmp_root/last.out" 2>&1
}

last_rc=0
run_launcher() {
    set +e
    launch "$@"
    last_rc=$?
    set -e
}

out_has() {
    grep -qF -- "$1" "$tmp_root/last.out"
}

same_as_orig() {
    # $1: path relative to the data dir
    cmp -s -- "$tmp_root/data-orig/$1" "$data/$1"
}

the_run_dir() {
    find "$runs" -mindepth 1 -maxdepth 1 -type d -name '*-s1' | head -n 1
}

lock_file_for_fixture() {
    printf '%s/%s.lock\n' "$state_dir" "$(sms_game_key "$game")"
}

journal_file() {
    printf '%s/%s.active\n' "$state_dir" "$(sms_game_key "$game")"
}

# Pre-run state for the function-level tests: snapshots and backup of a fake run.
prepare_function_run() {
    run_dir="$runs/20261208-000000-0000000a-s1"
    mkdir -p -- "$run_dir"
    sms_snapshot_mods "$game" "$run_dir/snapshots" || abort "mods snapshot failed"
    sms_backup_session "$data" "$run_dir" || abort "backup failed"
}

# A leftover journal for the fake run (state, PID, creation time).
make_journal() {
    mkdir -p -- "$state_dir"
    sms_journal_create "$(journal_file)" "20261208-000000-0000000a-s1" "$run_dir" "$data" "$game" "$run_dir/snapshots" || abort "journal"
    if [[ -n "${1:-}" ]]; then
        sms_journal_record_process "$(journal_file)" "$1" "$2" || abort "journal pid"
    fi
}

# Puts the scratch clone's scripts/ and smoke/ back to its HEAD (tracked or not).
reset_checkout_extras() {
    rm -rf -- "$checkout/scripts" "$checkout/smoke"
    git -C "$checkout" checkout -q -- . 2>/dev/null || true
}

# shellcheck source=lib/smoke-safety.sh
source "$script_dir/lib/smoke-safety.sh"

# ---------------------------------------------------------------------------
# Scratch clone for the build-input checks. Its main, the branch the launcher
# compares with, is the commit under test, so the tests run from any branch.
# ---------------------------------------------------------------------------
git clone --shared -q -- "$repo_root" "$checkout"
git -C "$checkout" checkout -q -B main

export EEF_SMOKE_TEST_RUNS_DIR="$runs" EEF_SMOKE_TEST_STARDEW_DATA_DIR="$data" EEF_SMOKE_TEST_STATE_DIR="$state_dir"
export STUB_GAME_DIR="$game" STUB_DATA_DIR="$data" CHECKOUT="$checkout"
guard_paths

# ===========================================================================
# Data-safety functions: snapshots, restore, comparison, journal, kill
# ===========================================================================
begin "safety: positive control: an unchanged state compares equal"
make_fixture
prepare_function_run
if sms_compare_session "$data" "$game" "$run_dir" "$run_dir/snapshots" ""; then ok; else bad "$(cat "$run_dir/comparison.txt")"; fi

begin "safety: an added save file is detected"
make_fixture; prepare_function_run
printf 'new\n' >"$data/Saves/Farm_1/Farm_1_old"
if ! sms_compare_session "$data" "$game" "$run_dir" "$run_dir/snapshots" "" &&
    grep -q '^  - Saves$' "$run_dir/comparison.txt" && grep -q 'Farm_1/Farm_1_old' "$run_dir/comparison.txt"; then
    ok
else bad "not detected"; fi

begin "safety: a removed save file is detected"
make_fixture; prepare_function_run
rm -- "$data/Saves/Farm_1/SaveGameInfo"
if ! sms_compare_session "$data" "$game" "$run_dir" "$run_dir/snapshots" "" &&
    grep -q '^  - Saves$' "$run_dir/comparison.txt" && grep -q 'SaveGameInfo' "$run_dir/comparison.txt"; then
    ok
else bad "not detected"; fi

begin "safety: a same-size save modification with preserved mtime is detected"
make_fixture; prepare_function_run
f="$data/Saves/Farm_1/Farm_1"
touch -r "$f" "$tmp_root/mtime-ref"
size_before="$(stat -c %s "$f")"
printf '<Farmer>xyz</Farmer>\n' >"$f"
touch -r "$tmp_root/mtime-ref" "$f"
if [[ "$(stat -c %s "$f")" == "$size_before" && "$(stat -c %Y "$f")" == "$(stat -c %Y "$tmp_root/mtime-ref")" ]] &&
    ! sms_compare_session "$data" "$game" "$run_dir" "$run_dir/snapshots" "" &&
    grep -q '^  - Saves$' "$run_dir/comparison.txt"; then
    ok
else bad "not detected (or the fixture did not keep size and mtime)"; fi

begin "safety: a Saves difference is not repaired by the restore"
mapfile -t prelogs <"$run_dir/snapshots/errorlogs-files.txt"
sms_restore_user_files "$data" "$run_dir" "$run_dir/backup" "${prelogs[@]}" || true
if grep -q 'xyz' "$f"; then ok; else bad "the save file was changed by the restore"; fi

begin "safety: restore makes settings and logs byte-identical and moves run-created SMAPI logs out"
make_fixture; prepare_function_run
mapfile -t prelogs <"$run_dir/snapshots/errorlogs-files.txt"
printf 'rewritten\n' >"$data/startup_preferences"
rm -- "$data/default_options"
printf 'run smapi log\n' >"$data/ErrorLogs/SMAPI-latest.txt"
rm -- "$data/ErrorLogs/game-log.txt"
printf 'run crash\n' >"$data/ErrorLogs/SMAPI-crash.txt"
if sms_restore_user_files "$data" "$run_dir" "$run_dir/backup" "${prelogs[@]}" &&
    same_as_orig startup_preferences && same_as_orig default_options &&
    same_as_orig ErrorLogs/SMAPI-latest.txt && same_as_orig ErrorLogs/game-log.txt &&
    [[ ! -e "$data/ErrorLogs/SMAPI-crash.txt" ]] &&
    grep -q 'run crash' "$run_dir/errorlogs/SMAPI-crash.txt" &&
    grep -q 'run smapi log' "$run_dir/errorlogs/SMAPI-latest.txt" &&
    [[ "$(cat "$run_dir/settings-replaced/startup_preferences")" == rewritten && ! -e "$run_dir/settings-replaced/default_options" ]] &&
    sms_compare_session "$data" "$game" "$run_dir" "$run_dir/snapshots" ""; then
    ok
else bad "restore incomplete: $(cat "$run_dir/comparison.txt" 2>/dev/null)"; fi

begin "safety: a failed log archive leaves the current log in place for retry"
make_fixture; prepare_function_run
mapfile -t prelogs <"$run_dir/snapshots/errorlogs-files.txt"
printf 'retain this log\n' >"$data/ErrorLogs/SMAPI-latest.txt"
if ! (
    cp() {
        [[ "${!#}" != "$run_dir/errorlogs/"* ]] || return 1
        command cp "$@"
    }
    sms_restore_user_files "$data" "$run_dir" "$run_dir/backup" "${prelogs[@]}"
) && grep -q 'retain this log' "$data/ErrorLogs/SMAPI-latest.txt" &&
    sms_restore_user_files "$data" "$run_dir" "$run_dir/backup" "${prelogs[@]}" &&
    same_as_orig ErrorLogs/SMAPI-latest.txt; then ok; else bad "log lost or retry failed"; fi

begin "safety: a failed settings archive leaves the current settings in place for retry"
make_fixture; prepare_function_run
mapfile -t prelogs <"$run_dir/snapshots/errorlogs-files.txt"
printf 'retain these settings\n' >"$data/startup_preferences"
if ! (
    cp() {
        [[ "${!#}" != "$run_dir/settings-replaced/"* ]] || return 1
        command cp "$@"
    }
    sms_restore_user_files "$data" "$run_dir" "$run_dir/backup" "${prelogs[@]}"
) && grep -q 'retain these settings' "$data/startup_preferences" &&
    sms_restore_user_files "$data" "$run_dir" "$run_dir/backup" "${prelogs[@]}" &&
    same_as_orig startup_preferences; then ok; else bad "settings lost or retry failed"; fi

begin "safety: a new non-SMAPI file in ErrorLogs is left in place and reported"
make_fixture; prepare_function_run
mapfile -t prelogs <"$run_dir/snapshots/errorlogs-files.txt"
printf 'other\n' >"$data/ErrorLogs/other-tool.txt"
sms_restore_user_files "$data" "$run_dir" "$run_dir/backup" "${prelogs[@]}" || true
if [[ -f "$data/ErrorLogs/other-tool.txt" && ! -e "$run_dir/errorlogs/other-tool.txt" ]] &&
    ! sms_compare_session "$data" "$game" "$run_dir" "$run_dir/snapshots" "" &&
    grep -q '^  - ErrorLogs$' "$run_dir/comparison.txt"; then
    ok
else bad "moved or not reported"; fi

begin "safety: a settings file absent before the run is moved into the run directory"
make_fixture
rm -- "$data/default_options" "$tmp_root/data-orig/default_options"
prepare_function_run
mapfile -t prelogs <"$run_dir/snapshots/errorlogs-files.txt"
printf 'created\n' >"$data/default_options"
if sms_restore_user_files "$data" "$run_dir" "$run_dir/backup" "${prelogs[@]}" &&
    [[ ! -e "$data/default_options" ]] && grep -q 'created' "$run_dir/settings-created/default_options" &&
    sms_compare_session "$data" "$game" "$run_dir" "$run_dir/snapshots" ""; then
    ok
else bad "not moved"; fi

begin "safety: a modified file in Mods/EideeEasyFishing is detected"
make_fixture; prepare_function_run
printf 'changed dll\n' >"$game/Mods/EideeEasyFishing/EideeEasyFishing.dll"
if ! sms_compare_session "$data" "$game" "$run_dir" "$run_dir/snapshots" "" &&
    grep -q '^  - Mods/EideeEasyFishing files$' "$run_dir/comparison.txt"; then ok; else bad "not detected"; fi

begin "safety: a new top-level folder in Mods is detected"
make_fixture; prepare_function_run
mkdir -- "$game/Mods/EideeEasyFishing.SmokeTest"
if ! sms_compare_session "$data" "$game" "$run_dir" "$run_dir/snapshots" "" &&
    grep -q '^  - Mods top-level listing$' "$run_dir/comparison.txt"; then ok; else bad "not detected"; fi

begin "safety: the owned process still running (PID and creation time match) is a difference"
make_fixture; prepare_function_run
printf '"StardewModdingAPI.exe","4242","Console","1","1 K"\r\n' >"$stub_state/procs/4242"
printf '111\n' >"$stub_state/ctime/4242"
if ! sms_compare_session "$data" "$game" "$run_dir" "$run_dir/snapshots" "4242" "111" &&
    grep -q 'owned process 4242 (running)' "$run_dir/comparison.txt"; then ok; else bad "not detected"; fi

begin "safety: a recorded PID whose creation time no longer matches is treated as gone and never killed"
: >"$stub_state/taskkill.log"
: >"$stub_state/kill.log"
if [[ "$(sms_owned_state 4242 222)" == "absent" ]] && sms_kill_owned 4242 222 &&
    [[ ! -s "$stub_state/taskkill.log" && ! -s "$stub_state/kill.log" && -f "$stub_state/procs/4242" ]] &&
    grep -qF -- '-ne [long]222)' "$stub_state/powershell.log" &&
    sms_compare_session "$data" "$game" "$run_dir" "$run_dir/snapshots" "4242" "222"; then
    ok
else bad "state=$(sms_owned_state 4242 222)"; fi

begin "safety: the held-handle kill terminates the matching process and confirms it is gone"
: >"$stub_state/kill.log"
if sms_kill_owned 4242 111 && [[ "$(cat "$stub_state/kill.log")" == "4242 111" && ! -f "$stub_state/procs/4242" ]] &&
    [[ ! -s "$stub_state/taskkill.log" ]]; then ok; else bad "kill.log=[$(cat "$stub_state/kill.log")]"; fi

begin "safety: a failed kill is not reported as gone"
printf '"StardewModdingAPI.exe","4243","Console","1","1 K"\r\n' >"$stub_state/procs/4243"
printf '333\n' >"$stub_state/ctime/4243"
: >"$stub_state/kill-fail"
if ! sms_kill_owned 4243 333 2>/dev/null && [[ -f "$stub_state/procs/4243" ]] &&
    ! sms_compare_session "$data" "$game" "$run_dir" "$run_dir/snapshots" "4243" "333" &&
    grep -q 'owned process 4243 (running)' "$run_dir/comparison.txt"; then ok; else bad "reported gone"; fi
rm -f -- "$stub_state/procs/4243" "$stub_state/ctime/4243" "$stub_state/kill-fail"

begin "safety: archived copies are never overwritten by a second move or collect"
make_fixture; prepare_function_run
mapfile -t prelogs <"$run_dir/snapshots/errorlogs-files.txt"
printf 'first crash\n' >"$data/ErrorLogs/SMAPI-crash.txt"
sms_restore_user_files "$data" "$run_dir" "$run_dir/backup" "${prelogs[@]}"
printf 'second crash\n' >"$data/ErrorLogs/SMAPI-crash.txt"
sms_restore_user_files "$data" "$run_dir" "$run_dir/backup" "${prelogs[@]}"
mkdir -p -- "$game/Mods-smoke/EideeEasyFishing.SmokeTest/out/r1"
printf 'one\n' >"$game/Mods-smoke/EideeEasyFishing.SmokeTest/out/r1/summary.json"
sms_collect_out "$game" r1 "$run_dir"
printf 'two\n' >"$game/Mods-smoke/EideeEasyFishing.SmokeTest/out/r1/summary.json"
sms_collect_out "$game" r1 "$run_dir"
if grep -q 'first crash' "$run_dir/errorlogs/SMAPI-crash.txt" && grep -q 'second crash' "$run_dir/errorlogs/SMAPI-crash.txt.2" &&
    grep -q one "$run_dir/out/summary.json" && grep -q two "$run_dir/out.2/summary.json"; then ok; else bad "overwritten"; fi

begin "safety: the lock key is the same for two spellings of the game folder"
make_fixture
ln -s "$game" "$tmp_root/game link"
k1="$(sms_game_key "$game")"
k2="$(sms_game_key "$tmp_root/game link")"
k3="$(sms_game_key "$tmp_root/fixture dir/../fixture dir/Stardew Valley/")"
if [[ -n "$k1" && "$k1" == "$k2" && "$k1" == "$k3" && "$k1" != "$(sms_game_key "$data")" ]]; then ok; else bad "$k1 $k2 $k3"; fi

begin "refusal: a lock taken through one spelling refuses a run through another"
mkdir -p -- "$state_dir"
exec 8>"$(lock_file_for_fixture)"
flock -n 8 || abort "could not take the test lock"
GAME_FOR_LAUNCH="$tmp_root/game link" run_launcher set --mod-checkout "$checkout" --session harness
exec 8>&-
if [[ "$last_rc" == 2 ]] && out_has "holds $(lock_file_for_fixture) (same game install)"; then ok; else bad "rc=$last_rc"; fi
rm -f -- "$tmp_root/game link"

begin "safety: journal values containing '=' round-trip"
make_fixture; prepare_function_run
make_journal
sms_journal_set "$(journal_file)" note 'a=b==c='
sms_journal_set "$(journal_file)" empty ''
if [[ "$(sms_journal_get "$(journal_file)" note)" == 'a=b==c=' && "$(sms_journal_get "$(journal_file)" empty)" == '' &&
    "$(sms_journal_get "$(journal_file)" run_dir)" == "$run_dir" && "$(sms_journal_get "$(journal_file)" state)" == "launching" ]]; then
    sms_journal_set "$(journal_file)" note 'x=y'
    if [[ "$(sms_journal_get "$(journal_file)" note)" == 'x=y' && "$(grep -c '^note=' "$(journal_file)")" == 1 ]]; then ok; else bad "rewrite"; fi
else bad "got: $(sms_journal_get "$(journal_file)" note)"; fi

begin "safety: a backup into an unwritable directory fails (function)"
make_fixture
locked="$runs/locked-run"
mkdir -p -- "$locked/backup"
chmod 555 "$locked/backup"
if [[ -w "$locked/backup" ]]; then
    echo "note: permissions are not enforced here; skipped"
    ok
elif ! sms_backup_session "$data" "$locked" 2>/dev/null; then ok; else bad "backup reported success"; fi

begin "safety: a leftover active journal whose state equals the snapshots clears itself"
make_fixture; prepare_function_run
make_journal 31337 555
STUB_DOTNET_MODE=fail run_launcher set --mod-checkout "$checkout" --session harness
if [[ "$last_rc" == 2 ]] && out_has "cleared the journal" && out_has "build failed" && [[ ! -e "$(journal_file)" ]]; then ok; else bad "rc=$last_rc"; fi

begin "safety: partial output stays unpublished, user files restore and recovery retries collection"
make_fixture; prepare_function_run
make_journal 31337 555
src="$game/Mods-smoke/EideeEasyFishing.SmokeTest/out/$(basename "$run_dir")"
mkdir -p -- "$src"
echo result >"$src/summary.json"
echo changed >"$data/default_options"
if ! (
    cp() {
        if [[ "$1" == -r ]]; then
            command cp "$src/summary.json" "${!#}"
            return 1
        fi
        command cp "$@"
    }
    sms_finish_from_journal "$(journal_file)"
) 2>/dev/null && [[ ! -e "$run_dir/out" && -f "$(journal_file)" ]] && same_as_orig default_options &&
    sms_recovery_check "$(journal_file)" >/dev/null && [[ ! -e "$(journal_file)" ]] &&
    cmp -s "$src/summary.json" "$run_dir/out/summary.json"; then ok; else bad "partial output or recovery"; fi

begin "safety: a journal that cannot be removed is never reported cleared"
make_fixture; prepare_function_run
make_journal 31337 555
if (
    rm() {
        [[ "${!#}" != "$(journal_file)" ]] || return 1
        command rm "$@"
    }
    ! sms_finish_from_journal "$(journal_file)" && ! sms_recovery_check "$(journal_file)" >/dev/null
) && [[ -f "$(journal_file)" ]]; then ok; else bad "journal removal failure ignored"; fi

begin "safety: a leftover launching journal refuses even when nothing differs"
make_fixture; prepare_function_run
make_journal
run_launcher set --mod-checkout "$checkout" --session harness
if [[ "$last_rc" == 2 ]] && out_has "Safety comparison: OK" && out_has "state 'launching'" && out_has "is pending" &&
    out_has "--restore-pending" && [[ -e "$(journal_file)" ]] && [[ ! -s "$stub_state/dotnet.log" ]]; then
    ok
else bad "rc=$last_rc"; fi

begin "safety: --restore-pending resolves a launching journal whose files are equal"
run_launcher set --restore-pending
if [[ "$last_rc" == 0 ]] && out_has "journal was cleared" && [[ ! -e "$(journal_file)" ]]; then ok; else bad "rc=$last_rc"; fi

begin "safety: a leftover journal whose files differ refuses with --restore-pending and restores nothing"
make_fixture; prepare_function_run
make_journal 31337 555
printf 'rewritten\n' >>"$data/startup_preferences"
printf 'run log\n' >"$data/ErrorLogs/SMAPI-latest.txt"
printf 'run crash\n' >"$data/ErrorLogs/SMAPI-crash.txt"
run_launcher set --mod-checkout "$checkout" --session harness
if [[ "$last_rc" == 2 ]] && out_has "refused: the restore of run 20261208-000000-0000000a-s1 is pending" &&
    out_has "scripts/smoke-run.sh --restore-pending" && out_has "  - settings files" && out_has "SMAPI-crash.txt" &&
    [[ -e "$(journal_file)" ]] && ! same_as_orig startup_preferences && [[ -e "$data/ErrorLogs/SMAPI-crash.txt" ]] &&
    [[ ! -s "$stub_state/dotnet.log" ]]; then
    ok
else bad "rc=$last_rc"; fi

begin "safety: --restore-pending is refused while a game process runs"
printf '"Stardew Valley.exe","777","Console","1","1 K"\r\n' >"$stub_state/procs/777"
run_launcher set --restore-pending
if [[ "$last_rc" == 2 ]] && out_has "Stardew Valley or SMAPI is running" && [[ -e "$(journal_file)" ]] && ! same_as_orig startup_preferences; then ok; else bad "rc=$last_rc"; fi
rm -f -- "$stub_state/procs/777"

begin "safety: --restore-pending then restores from the backups"
run_launcher set --restore-pending
if [[ "$last_rc" == 0 ]] && out_has "Restored run 20261208-000000-0000000a-s1" && [[ ! -e "$(journal_file)" ]] &&
    same_as_orig startup_preferences && same_as_orig ErrorLogs/SMAPI-latest.txt &&
    [[ ! -e "$data/ErrorLogs/SMAPI-crash.txt" && -f "$run_dir/errorlogs/SMAPI-crash.txt" ]]; then
    ok
else bad "rc=$last_rc"; fi

begin "safety: recovery detects a Saves change after a run that died after its restore"
make_fixture; prepare_function_run
make_journal 31337 555
printf 'stray\n' >"$data/Saves/Farm_1/Farm_1_STRAY"
run_launcher set --mod-checkout "$checkout" --session harness
if [[ "$last_rc" == 2 ]] && out_has "  - Saves" && out_has "is pending" && [[ -e "$(journal_file)" ]] &&
    [[ -f "$data/Saves/Farm_1/Farm_1_STRAY" ]]; then
    ok
else bad "rc=$last_rc"; fi

begin "safety: --restore-pending never repairs a Saves difference and keeps the journal"
run_launcher set --restore-pending
if [[ "$last_rc" == 1 ]] && out_has "differences remain" && out_has "NOT repaired" && out_has "rm -- '$(journal_file)'" &&
    [[ -e "$(journal_file)" && -f "$data/Saves/Farm_1/Farm_1_STRAY" ]]; then
    ok
else bad "rc=$last_rc"; fi

begin "safety: a journal in state launching with a game process running refuses"
make_fixture; prepare_function_run
make_journal
printf '"StardewModdingAPI.exe","888","Console","1","1 K"\r\n' >"$stub_state/procs/888"
run_launcher set --mod-checkout "$checkout" --session harness
if [[ "$last_rc" == 2 ]] && out_has "an unfinished run (20261208-000000-0000000a-s1" && out_has "is running" &&
    [[ "$(sms_journal_get "$(journal_file)" state)" == "launching" ]] && [[ ! -s "$stub_state/kill.log" ]]; then
    ok
else bad "rc=$last_rc"; fi
rm -f -- "$stub_state/procs/888"

begin "safety: another checkout's launcher finds the journal and restores the run"
make_fixture; prepare_function_run
make_journal 31337 555
printf 'rewritten\n' >>"$data/startup_preferences"
mkdir -p -- "$checkout/scripts" "$checkout/smoke/EideeEasyFishing.SmokeTest"
cp -r -- "$repo_root/scripts/." "$checkout/scripts/"
cp -- "$repo_root/smoke/EideeEasyFishing.SmokeTest.sln" "$checkout/smoke/"
cp -- "$repo_root/smoke/EideeEasyFishing.SmokeTest/"*.cs "$repo_root/smoke/EideeEasyFishing.SmokeTest/"*.csproj \
    "$repo_root/smoke/EideeEasyFishing.SmokeTest/manifest.json" "$checkout/smoke/EideeEasyFishing.SmokeTest/"
LAUNCHER="$checkout/scripts/smoke-run.sh" RUNS_FOR_LAUNCH="$tmp_root/runs-other" run_launcher set --session harness
rc1=$last_rc
out1="$(cat "$tmp_root/last.out")"
LAUNCHER="$checkout/scripts/smoke-run.sh" RUNS_FOR_LAUNCH="$tmp_root/runs-other" run_launcher set --restore-pending
if [[ "$rc1" == 2 && "$out1" == *"run directory $run_dir"* && "$out1" == *"is pending"* ]] &&
    [[ "$last_rc" == 0 ]] && out_has "Restored run 20261208-000000-0000000a-s1" && same_as_orig startup_preferences &&
    [[ ! -e "$(journal_file)" ]]; then
    ok
else bad "rc1=$rc1 rc=$last_rc"; fi
reset_checkout_extras

begin "safety: an unwritable backup directory refuses before arming the restore (launcher)"
make_fixture
STUB_DOTNET_MODE=lock-backup run_launcher set --mod-checkout "$checkout" --session harness
rd="$(the_run_dir)"
if [[ -z "$rd" || ! -d "$rd/backup" ]]; then
    bad "the launcher did not reach the backup (rc=$last_rc)"
elif [[ -w "$rd/backup" ]]; then
    echo "note: permissions are not enforced here; skipped"
    ok
elif [[ "$last_rc" == 2 ]] && out_has "refused: the backup into" && [[ ! -e "$(journal_file)" ]] &&
    [[ -f "$game/Mods-smoke/EideeEasyFishing.SmokeTest/old-build.dll" ]] && ! out_has "Restoring" && ! out_has "Launching" &&
    [[ ! -s "$stub_state/powershell.log" ]] && same_as_orig startup_preferences; then
    ok
else bad "rc=$last_rc"; fi

# ===========================================================================
# Refusals before launch
# ===========================================================================
begin "refusal: SDV_GAME_DIR unset refuses with exit 2"
make_fixture
run_launcher unset --session harness
if [[ "$last_rc" == 2 ]] && out_has "refused: SDV_GAME_DIR is not set" && [[ ! -s "$stub_state/dotnet.log" ]]; then ok; else bad "rc=$last_rc"; fi

begin "refusal: a modified *.csproj in the mod project refuses without --accept-build-changes"
make_fixture
printf '<!-- local change -->\n' >>"$checkout/EideeEasyFishing/EideeEasyFishing.csproj"
run_launcher set --mod-checkout "$checkout" --session harness
if [[ "$last_rc" == 2 ]] && out_has "refused: build inputs differ from main" &&
    out_has "uncommitted:" && out_has "EideeEasyFishing/EideeEasyFishing.csproj" && [[ ! -s "$stub_state/dotnet.log" ]]; then
    ok
else bad "rc=$last_rc"; fi

begin "refusal: a committed *.csproj change since main refuses too"
git -C "$checkout" checkout -q -b smoke-test-change
git -C "$checkout" -c user.name=smoke-test -c user.email=smoke-test@example.invalid commit -q -am "change build input"
run_launcher set --mod-checkout "$checkout" --session harness
if [[ "$last_rc" == 2 ]] && out_has "refused: build inputs differ from main" && out_has "committed since main:"; then ok; else bad "rc=$last_rc"; fi

begin "refusal: a tag named main does not hide a committed *.csproj change"
git -C "$checkout" update-ref refs/tags/main HEAD
run_launcher set --mod-checkout "$checkout" --session harness
git -C "$checkout" update-ref -d refs/tags/main
if [[ "$last_rc" == 2 ]] && out_has "refused: build inputs differ from main" && out_has "committed since main:"; then ok; else bad "rc=$last_rc"; fi

begin "refusal: --accept-build-changes passes the build-input check"
STUB_DOTNET_MODE=fail run_launcher set --mod-checkout "$checkout" --accept-build-changes --session harness
if [[ "$last_rc" == 2 ]] && out_has "building despite build inputs" && out_has "build failed" && ! out_has "build inputs differ from main;"; then ok; else bad "rc=$last_rc"; fi

begin "refusal: a new Directory.Build.props at the checkout root refuses"
git -C "$checkout" checkout -q main
printf '<Project/>\n' >"$checkout/Directory.Build.props"
run_launcher set --mod-checkout "$checkout" --session harness
rm -f -- "$checkout/Directory.Build.props"
if [[ "$last_rc" == 2 ]] && out_has "refused: build inputs differ from main" && out_has "Directory.Build.props"; then ok; else bad "rc=$last_rc"; fi

begin "refusal: positive control: an unchanged checkout passes the build-input check"
STUB_DOTNET_MODE=fail run_launcher set --mod-checkout "$checkout" --session harness
if [[ "$last_rc" == 2 ]] && out_has "refused: the mod (" && out_has "build failed" && ! out_has "differ from main"; then ok; else bad "rc=$last_rc"; fi

begin "refusal: the default checkout with changed and untracked smoke/ projects passes the build-input check"
# The launcher copy runs from the clone, so the clone is its default checkout.
# The smoke project may be tracked (on main) or not (an older checkout): both
# a changed and a new csproj under smoke/ must leave the gate alone.
mkdir -p -- "$checkout/scripts" "$checkout/smoke/EideeEasyFishing.SmokeTest" "$checkout/smoke/Extra"
cp -r -- "$repo_root/scripts/." "$checkout/scripts/"
cp -- "$repo_root/smoke/EideeEasyFishing.SmokeTest.sln" "$checkout/smoke/"
cp -- "$repo_root/smoke/EideeEasyFishing.SmokeTest/"*.cs "$repo_root/smoke/EideeEasyFishing.SmokeTest/"*.csproj \
    "$repo_root/smoke/EideeEasyFishing.SmokeTest/manifest.json" "$checkout/smoke/EideeEasyFishing.SmokeTest/"
printf '<!-- local change -->\n' >>"$checkout/smoke/EideeEasyFishing.SmokeTest/EideeEasyFishing.SmokeTest.csproj"
printf '<Project/>\n' >"$checkout/smoke/Extra/Extra.csproj"
git -C "$checkout" status --porcelain --untracked-files=all | grep -q 'smoke/Extra/Extra.csproj' ||
    abort "the scratch smoke/Extra project is not untracked"
git -C "$checkout" status --porcelain --untracked-files=all | grep -q 'smoke/EideeEasyFishing.SmokeTest/EideeEasyFishing.SmokeTest.csproj' ||
    abort "the scratch smoke project change is not visible to git"
STUB_DOTNET_MODE=fail LAUNCHER="$checkout/scripts/smoke-run.sh" run_launcher set --session harness
if [[ "$last_rc" == 2 ]] && out_has "Building mod ($checkout)" && out_has "build failed" && ! out_has "differ from main"; then ok; else bad "rc=$last_rc"; fi
reset_checkout_extras

begin "refusal: Mods-smoke replaced by a symlink refuses with exit 2"
make_fixture
mkdir -p -- "$tmp_root/elsewhere"
rm -rf -- "$game/Mods-smoke"
ln -s "$tmp_root/elsewhere" "$game/Mods-smoke"
run_launcher set --mod-checkout "$checkout" --session harness
if [[ "$last_rc" == 2 ]] && out_has "refused: Mods-smoke:" && out_has "symbolic link or junction" &&
    [[ -z "$(ls -A "$tmp_root/elsewhere")" ]] && [[ ! -s "$stub_state/dotnet.log" ]]; then
    ok
else bad "rc=$last_rc"; fi

begin "refusal: a Saves folder that is a symlink refuses"
make_fixture
mv -- "$data/Saves" "$tmp_root/saves-elsewhere"
ln -s "$tmp_root/saves-elsewhere" "$data/Saves"
run_launcher set --mod-checkout "$checkout" --session harness
if [[ "$last_rc" == 2 ]] && out_has "refused: StardewValley data folder:" && out_has "Saves is a symbolic link or junction"; then ok; else bad "rc=$last_rc"; fi
rm -f -- "$data/Saves"
rm -rf -- "$tmp_root/saves-elsewhere"

begin "refusal: a session token like --mods-path refuses"
make_fixture
run_launcher set --mod-checkout "$checkout" --session "harness,--mods-path"
rc1=$last_rc
out1="$(cat "$tmp_root/last.out")"
run_launcher set --mod-checkout "$checkout" --session "_harness"
if [[ "$rc1" == 2 && "$out1" == *"refused: --session checks are comma-separated ids that start with a letter or digit"* ]] &&
    [[ "$last_rc" == 2 ]] && out_has "start with a letter or digit" && [[ ! -s "$stub_state/dotnet.log" ]]; then
    ok
else bad "rc1=$rc1 rc=$last_rc"; fi

for mixed in "harness,multiplayer" "split_screen_join,regression" "treasure_auto_collected,split_screen_fishing"; do
    begin "refusal: a later session mixing split-screen and ordinary checks ($mixed) stops before any build or launch"
    make_fixture
    run_launcher set --mod-checkout "$checkout" --session harness --session "$mixed"
    if [[ "$last_rc" == 2 && ! -s "$stub_state/dotnet.log" && ! -s "$stub_state/powershell.log" ]] &&
        out_has "separate --session" && out_has "refused: invalid session: $mixed" && [[ ! -e "$(journal_file)" ]]; then
        ok
    else bad "rc=$last_rc"; fi
done

begin "refusal: Mods-smoke with an unexpected entry refuses"
make_fixture
mkdir -- "$game/Mods-smoke/SomeOtherMod"
run_launcher set --mod-checkout "$checkout" --session harness
if [[ "$last_rc" == 2 ]] && out_has "unexpected entry" && out_has "SomeOtherMod"; then ok; else bad "rc=$last_rc"; fi

begin "refusal: a running game refuses"
make_fixture
printf '"Stardew Valley.exe","777","Console","1","1 K"\r\n' >"$stub_state/procs/777"
run_launcher set --mod-checkout "$checkout" --session harness
if [[ "$last_rc" == 2 ]] && out_has "refused: Stardew Valley or SMAPI is running"; then ok; else bad "rc=$last_rc"; fi
rm -f -- "$stub_state/procs/777"

begin "refusal: an unreadable process list refuses"
make_fixture
: >"$stub_state/tasklist-fail"
run_launcher set --mod-checkout "$checkout" --session harness
if [[ "$last_rc" == 2 ]] && out_has "the Windows process list is unreadable"; then ok; else bad "rc=$last_rc"; fi
rm -f -- "$stub_state/tasklist-fail"

begin "refusal: the game-keyed lock held by another run refuses"
make_fixture
mkdir -p -- "$state_dir"
exec 8>"$(lock_file_for_fixture)"
flock -n 8 || abort "could not take the test lock"
run_launcher set --mod-checkout "$checkout" --session harness
exec 8>&-
if [[ "$last_rc" == 2 ]] && out_has "another scripts/smoke-run.sh run holds $(lock_file_for_fixture) (same game install)"; then ok; else bad "rc=$last_rc"; fi

begin "refusal: a failed build that deployed into Mods is still caught by the Mods comparison"
make_fixture
STUB_DOTNET_MODE=deploy-fail run_launcher set --mod-checkout "$checkout" --session harness
if [[ "$last_rc" == 1 ]] && out_has "the builds changed" && [[ ! -s "$stub_state/powershell.log" ]]; then ok; else bad "rc=$last_rc"; fi

# ===========================================================================
# Whole runs with the fake game
# ===========================================================================
printf '{"AutoRecast":false}\n' >"$tmp_root/session-config.json"

begin "refusal: a later session config in Mods-smoke survives the first install"
make_fixture
input_config="$game/Mods-smoke/EideeEasyFishing/config.json"
mkdir -p -- "$(dirname "$input_config")"
cp "$tmp_root/session-config.json" "$input_config"
run_launcher set --mod-checkout "$checkout" --session harness --session "harness@$input_config"
if [[ "$last_rc" == 2 && ! -s "$stub_state/dotnet.log" ]] && out_has "outside Mods-smoke" &&
    cmp -s "$tmp_root/session-config.json" "$input_config"; then ok; else bad "rc=$last_rc"; fi

begin "run: PASS gives exit 0, installs exactly two mods, restores everything"
make_fixture
STUB_GAME_MODE=pass run_launcher set --mod-checkout "$checkout" --session "harness@$tmp_root/session-config.json"
rd="$(the_run_dir)"
ms_listing="$(find "$game/Mods-smoke" -mindepth 1 -maxdepth 1 -printf '%y %f\n' | LC_ALL=C sort | tr '\n' ' ')"
if [[ "$last_rc" == 0 ]] && out_has "Safety comparison: OK" && out_has "Launched SMAPI, Windows PID $GAME_PID (created $GAME_CTIME)" &&
    [[ "$ms_listing" == "d EideeEasyFishing d EideeEasyFishing.SmokeTest f SMAPI-config.json " ]] &&
    cmp -s "$tmp_root/session-config.json" "$game/Mods-smoke/EideeEasyFishing/config.json" &&
    [[ -f "$game/Mods-smoke/EideeEasyFishing/manifest.json" && -d "$game/Mods-smoke/EideeEasyFishing/i18n" ]] &&
    [[ -f "$game/Mods-smoke/EideeEasyFishing.SmokeTest/manifest.json" ]] &&
    [[ ! -e "$game/Mods-smoke/EideeEasyFishing.SmokeTest/old-build.dll" ]] &&
    same_as_orig startup_preferences && same_as_orig ErrorLogs/SMAPI-latest.txt && same_as_orig ErrorLogs/game-log.txt &&
    grep -q 'fake log' "$rd/errorlogs/SMAPI-latest.txt" && [[ -f "$rd/out/summary.json" && -f "$rd/result.txt" ]] &&
    grep -q '^exit_code=0$' "$rd/result.txt" && [[ ! -e "$(journal_file)" ]] &&
    [[ "$(grep -c -- '-p:EnableModDeploy=false -p:EnableModZip=false' "$stub_state/dotnet.log")" == 2 ]] &&
    [[ "$(grep -c -- '--disable-build-servers' "$stub_state/dotnet.log")" == 2 ]] && ! grep -q FD9_OPEN "$stub_state/dotnet.log" &&
    grep -qF -- "-ArgumentList '--mods-path Mods-smoke --no-terminal --eef-smoke-run harness --eef-smoke-run-id $(basename -- "$rd")' -PassThru" "$stub_state/powershell.log" &&
    [[ ! -s "$stub_state/cmd.log" ]] && ! grep -q 'GetFolderPath' "$stub_state/powershell.log" &&
    [[ ! -s "$stub_state/taskkill.log" ]]; then
    ok
else bad "rc=$last_rc mods-smoke=[$ms_listing]"; fi

begin "run: without a session config the mod's config.json is reset"
make_fixture
STUB_GAME_MODE=pass run_launcher set --mod-checkout "$checkout" --session harness
if [[ "$last_rc" == 0 && ! -e "$game/Mods-smoke/EideeEasyFishing/config.json" ]]; then ok; else bad "rc=$last_rc"; fi

begin "run: a FAIL check gives exit 1"
make_fixture
STUB_GAME_MODE=fail run_launcher set --mod-checkout "$checkout" --session harness
if [[ "$last_rc" == 1 ]] && out_has "FAIL harness_guards_active" && out_has "Safety comparison: OK"; then ok; else bad "rc=$last_rc"; fi

begin "run: an incomplete summary gives exit 3"
make_fixture
STUB_GAME_MODE=incomplete run_launcher set --mod-checkout "$checkout" --session harness
if [[ "$last_rc" == 3 ]] && out_has "summary.json is incomplete: harness_error: boom"; then ok; else bad "rc=$last_rc"; fi

begin "run: a malformed summary (complete is the string \"true\") gives exit 3"
make_fixture
STUB_GAME_MODE=stringcomplete run_launcher set --mod-checkout "$checkout" --session harness
if [[ "$last_rc" == 3 ]] && out_has "summary.json is incomplete"; then ok; else bad "rc=$last_rc"; fi

begin "run: a malformed summary (status other than PASS/FAIL/SKIP) gives exit 3"
make_fixture
STUB_GAME_MODE=badstatus run_launcher set --mod-checkout "$checkout" --session harness
if [[ "$last_rc" == 3 ]] && out_has "status other than PASS, FAIL or SKIP"; then ok; else bad "rc=$last_rc"; fi

begin "run: a summary without a selected check gives exit 3"
make_fixture
STUB_GAME_MODE=omit run_launcher set --mod-checkout "$checkout" --session selftest_hang
if [[ "$last_rc" == 3 ]] && out_has "summary.json lacks selected checks: selftest_hang"; then ok; else bad "rc=$last_rc"; fi

begin "run: positive control: a summary with every selected check gives exit 0"
make_fixture
STUB_GAME_MODE=pass run_launcher set --mod-checkout "$checkout" --session selftest_hang
if [[ "$last_rc" == 0 ]] && out_has "PASS selftest_hang"; then ok; else bad "rc=$last_rc"; fi

begin "run: a guard-verification abort gives exit 1 and stops the later sessions"
make_fixture
STUB_GAME_MODE=guards run_launcher set --mod-checkout "$checkout" --selftest-guard-fail --session harness --session harness
if [[ "$last_rc" == 1 ]] && out_has "guard verification failed" && grep -q -- '--eef-smoke-selftest-guard-fail' "$stub_state/powershell.log" &&
    out_has "not run (an earlier session stopped the run)" && [[ "$(grep -c 'Start-Process' "$stub_state/powershell.log")" == 1 ]]; then
    ok
else bad "rc=$last_rc"; fi

begin "run: a crash without summary gives exit 3 and moves the crash log out"
make_fixture
STUB_GAME_MODE=crash run_launcher set --mod-checkout "$checkout" --session harness
rd="$(the_run_dir)"
if [[ "$last_rc" == 3 ]] && out_has "summary.json is missing" && [[ ! -e "$data/ErrorLogs/SMAPI-crash.txt" ]] &&
    [[ -f "$rd/errorlogs/SMAPI-crash.txt" ]] && out_has "Safety comparison: OK"; then
    ok
else bad "rc=$last_rc"; fi

begin "run: a run-created SMAPI-crash.txt gives exit 3 even with a passing summary"
make_fixture
STUB_GAME_MODE=crashlog run_launcher set --mod-checkout "$checkout" --session harness
if [[ "$last_rc" == 3 ]] && out_has "PASS harness_guards_active" && out_has "the run wrote SMAPI-crash.txt"; then ok; else bad "rc=$last_rc"; fi

begin "run: a settings file the run created is moved into the run directory"
make_fixture
rm -- "$data/default_options" "$tmp_root/data-orig/default_options"
STUB_GAME_MODE=settings run_launcher set --mod-checkout "$checkout" --session harness
rd="$(the_run_dir)"
if [[ "$last_rc" == 0 ]] && [[ ! -e "$data/default_options" && -f "$rd/settings-created/default_options" ]] && out_has "Safety comparison: OK"; then ok; else bad "rc=$last_rc"; fi

begin "run: a non-SMAPI file the run left in ErrorLogs is not moved and is reported"
make_fixture
STUB_GAME_MODE=otherlog run_launcher set --mod-checkout "$checkout" --session harness
if [[ "$last_rc" == 1 ]] && [[ -f "$data/ErrorLogs/other-tool.txt" ]] && out_has "DIFFERENCES FOUND" && out_has "  - ErrorLogs"; then ok; else bad "rc=$last_rc"; fi

begin "run: no world-ready marker within the startup cap kills exactly the owned PID and exits 3"
make_fixture
STUB_GAME_MODE=nostart run_launcher set --mod-checkout "$checkout" --startup-sec 2 --session harness
if [[ "$last_rc" == 3 ]] && out_has "startup-timeout" && [[ "$(cat "$stub_state/kill.log")" == "$GAME_PID $GAME_CTIME" && ! -s "$stub_state/taskkill.log" ]] &&
    out_has "Safety comparison: OK" && same_as_orig startup_preferences && [[ ! -e "$(journal_file)" ]]; then
    ok
else bad "rc=$last_rc kill=[$(cat "$stub_state/kill.log" 2>/dev/null)]"; fi

begin "run: passing the deadline after world ready kills exactly the owned PID and exits 3"
make_fixture
STUB_GAME_MODE=hang run_launcher set --mod-checkout "$checkout" --deadline-sec 2 --session harness
if [[ "$last_rc" == 3 ]] && out_has "world ready" && out_has "deadline" && [[ "$(cat "$stub_state/kill.log")" == "$GAME_PID $GAME_CTIME" && ! -s "$stub_state/taskkill.log" ]] &&
    out_has "Safety comparison: OK" && [[ ! -e "$(journal_file)" ]]; then
    ok
else bad "rc=$last_rc kill=[$(cat "$stub_state/kill.log" 2>/dev/null)]"; fi

begin "run: a failed kill at the deadline is reported as a difference, never as gone"
make_fixture
: >"$stub_state/kill-fail"
STUB_GAME_MODE=hang run_launcher set --mod-checkout "$checkout" --deadline-sec 2 --session harness
if [[ "$last_rc" == 3 ]] && out_has "may still be running" && out_has "SAFETY PROBLEMS" && ! out_has "Safety comparison: OK" &&
    [[ -f "$stub_state/procs/$GAME_PID" && "$(sms_journal_get "$(journal_file)" state)" == "active" ]] &&
    [[ ! -s "$stub_state/kill.log" && ! -s "$stub_state/taskkill.log" ]]; then
    ok
else bad "rc=$last_rc"; fi
rm -f -- "$stub_state/kill-fail"
kill -TERM "$(cat -- "$stub_state/linux/$GAME_PID")" 2>/dev/null || true
rm -f -- "$stub_state/procs/$GAME_PID" "$stub_state/ctime/$GAME_PID" "$stub_state/linux/$GAME_PID"

begin "run: --lang ja appends --eef-smoke-lang ja to every launch"
make_fixture
STUB_GAME_MODE=pass run_launcher set --mod-checkout "$checkout" --lang ja --session harness --session harness
if [[ "$last_rc" == 0 && "$(grep -c 'Start-Process' "$stub_state/powershell.log")" == 2 ]] &&
    [[ "$(grep -cF -- "--eef-smoke-run-id $(basename -- "$(the_run_dir)") --eef-smoke-lang ja' -PassThru" "$stub_state/powershell.log")" == 1 ]] &&
    [[ "$(grep -cF -- " --eef-smoke-lang ja' -PassThru" "$stub_state/powershell.log")" == 2 ]] &&
    grep -q '^lang=ja$' "$(the_run_dir)/session.txt"; then
    ok
else bad "rc=$last_rc"; fi

begin "run: an invalid --lang value refuses with exit 2 before anything happens"
make_fixture
run_launcher set --mod-checkout "$checkout" --lang JA --session harness
rc1=$last_rc
out1="$(cat "$tmp_root/last.out")"
run_launcher set --mod-checkout "$checkout" --lang "ja " --session harness
if [[ "$rc1" == 2 && "$out1" == *"refused: --lang must be exactly en, ja or zh (got: JA)"* && "$last_rc" == 2 ]] &&
    out_has "--lang must be exactly en, ja or zh" && [[ ! -s "$stub_state/powershell.log" && ! -s "$stub_state/dotnet.log" ]] &&
    [[ ! -d "$state_dir" ]] && [[ -z "$(ls -A "$runs")" ]]; then
    ok
else bad "rc1=$rc1 rc=$last_rc"; fi

begin "profile: the real main.json is valid and lists only catalog or launcher check ids"
sms_read_catalog "$repo_root/smoke/EideeEasyFishing.SmokeTest/CheckCatalog.cs" >"$tmp_root/catalog.txt" || abort "cannot read the real catalog"
profiles_ok=1
sms_validate_profile "$repo_root/smoke/profiles/main.json" || profiles_ok=0
while IFS= read -r id; do
    [[ "$id" == "i18n_keys_complete" ]] && continue
    grep -q "^check $id " "$tmp_root/catalog.txt" || { echo "  main.json lists $id, not in the catalog"; profiles_ok=0; }
done < <(jq -r '.expected | keys[]' "$repo_root/smoke/profiles/main.json")
if (( profiles_ok == 1 )); then ok; else bad "invalid profile shape or ids"; fi

begin "profile: a run that matches its profile exits 0"
make_fixture
STUB_GAME_MODE=pass STUB_STATUS_OVERRIDES="harness_language_applied=SKIP" \
    run_launcher set --mod-checkout "$checkout" --profile main --session harness
rd="$(the_run_dir)"
if [[ "$last_rc" == 0 ]] && out_has "as expected harness_language_applied: SKIP" &&
    out_has "as expected i18n_keys_complete: PASS" &&
    out_has "profile: matches profile (4 checks as expected, 0 of them expected FAILs)" &&
    grep -q '^profile: matches profile' "$rd/profile-comparison.txt" && grep -q 'matches profile' "$rd/result.txt" &&
    grep -q "^profile=$repo_root/smoke/profiles/main.json$" "$rd/session.txt"; then
    ok
else bad "rc=$last_rc"; fi

begin "profile: language verification must pass when --lang is supplied"
make_fixture
STUB_GAME_MODE=pass run_launcher set --mod-checkout "$checkout" --profile main --session harness --lang ja
if [[ "$last_rc" == 0 ]] && out_has "as expected harness_language_applied: PASS"; then ok; else bad "rc=$last_rc"; fi

begin "multiplayer: a separate session runs only guards, language, join and fishing, in order"
make_fixture
STUB_GAME_MODE=pass run_launcher set --mod-checkout "$checkout" --session harness --session multiplayer --lang ja --profile main
rd="$(the_run_dir)"
second="${rd%-s1}-s2"
if [[ "$last_rc" == 0 && "$(grep -c 'Start-Process' "$stub_state/powershell.log")" == 2 ]] &&
    ! grep -q 'split_screen_' "$rd/expected-checks.txt" &&
    diff -u <(printf 'check %s\n' harness_guards_active harness_language_applied split_screen_join split_screen_fishing) "$second/expected-checks.txt" &&
    grep -qF -- "--eef-smoke-run multiplayer --eef-smoke-run-id $(basename -- "$second") --eef-smoke-lang ja" "$stub_state/powershell.log" &&
    grep -q 'matches profile (5 checks as expected' "$second/profile-comparison.txt" &&
    grep -q 'Safety comparison: OK' "$second/comparison.txt" && same_as_orig startup_preferences &&
    same_as_orig ErrorLogs/SMAPI-latest.txt && [[ ! -e "$(journal_file)" ]]; then
    ok
else bad "rc=$last_rc"; fi

begin "multiplayer: each check can be selected separately and a fishing failure exits 1"
make_fixture
STUB_GAME_MODE=pass STUB_STATUS_OVERRIDES="split_screen_fishing=FAIL" \
    run_launcher set --mod-checkout "$checkout" --session split_screen_join --session split_screen_fishing --profile main
rd="$(the_run_dir)"
if [[ "$last_rc" == 1 ]] && out_has "-s1: exit 0" && out_has "-s2: exit 1" &&
    diff -u <(printf 'check %s\n' harness_guards_active split_screen_join) "$rd/expected-checks.txt" &&
    diff -u <(printf 'check %s\n' harness_guards_active split_screen_fishing) "${rd%-s1}-s2/expected-checks.txt" &&
    out_has "MISMATCH split_screen_fishing: expected PASS, got FAIL" && [[ ! -e "$(journal_file)" ]]; then
    ok
else bad "rc=$last_rc"; fi

begin "multiplayer: a summary containing only the guard cannot pass"
make_fixture
STUB_GAME_MODE=omit run_launcher set --mod-checkout "$checkout" --session multiplayer --lang ja --profile main
if [[ "$last_rc" == 3 ]] && out_has "summary.json lacks selected checks: harness_language_applied split_screen_join split_screen_fishing" &&
    same_as_orig startup_preferences && [[ ! -e "$(journal_file)" ]]; then ok; else bad "rc=$last_rc"; fi

begin "profile: --lang cannot silently skip language verification"
make_fixture
STUB_GAME_MODE=pass STUB_STATUS_OVERRIDES="harness_language_applied=SKIP" \
    run_launcher set --mod-checkout "$checkout" --profile main --session harness --lang en
if [[ "$last_rc" == 1 ]] && out_has "MISMATCH harness_language_applied: expected PASS, got SKIP"; then ok; else bad "rc=$last_rc"; fi

begin "profile: a mismatch gives exit 1"
make_fixture
STUB_GAME_MODE=pass run_launcher set --mod-checkout "$checkout" --profile main --session harness
if [[ "$last_rc" == 1 ]] && out_has "MISMATCH harness_language_applied: expected SKIP, got PASS" && out_has "profile: 1 MISMATCH(es)"; then ok; else bad "rc=$last_rc"; fi

begin "profile: an expected FAIL still gives exit 1 and reports a match"
make_fixture
STUB_GAME_MODE=pass STUB_STATUS_OVERRIDES="harness_language_applied=SKIP,selftest_timeout=FAIL" \
    run_launcher set --mod-checkout "$checkout" --profile "$repo_root/smoke/profiles/main.json" --session harness,selftest_timeout
if [[ "$last_rc" == 1 ]] && out_has "as expected selftest_timeout: FAIL" &&
    out_has "profile: matches profile (5 checks as expected, 1 of them expected FAILs)"; then
    ok
else bad "rc=$last_rc"; fi

begin "profile: a selected check missing from the profile is a mismatch"
make_fixture
jq 'del(.expected.cast_driver_lands_partial_power)' "$repo_root/smoke/profiles/main.json" >"$tmp_root/partial-profile.json"
STUB_GAME_MODE=pass STUB_STATUS_OVERRIDES="harness_language_applied=SKIP" \
    run_launcher set --mod-checkout "$checkout" --profile "$tmp_root/partial-profile.json" --session harness
if [[ "$last_rc" == 1 ]] && out_has "MISMATCH cast_driver_lands_partial_power: not in the profile (got PASS)"; then ok; else bad "rc=$last_rc"; fi

begin "profile: a malformed or missing profile refuses with exit 2 before anything else"
make_fixture
printf '{"description":"x","expected":{"harness_guards_active":"MAYBE"}}\n' >"$tmp_root/bad-profile.json"
run_launcher set --mod-checkout "$checkout" --profile "$tmp_root/bad-profile.json" --session harness
rc1=$last_rc
out1="$(cat "$tmp_root/last.out")"
run_launcher set --mod-checkout "$checkout" --profile no-such-profile --session harness
if [[ "$rc1" == 2 && "$out1" == *"refused: profile is malformed"* ]] && [[ "$last_rc" == 2 ]] &&
    out_has "refused: profile not found: $repo_root/smoke/profiles/no-such-profile.json" &&
    [[ ! -s "$stub_state/dotnet.log" && ! -s "$stub_state/powershell.log" && ! -d "$state_dir" ]] && [[ -z "$(ls -A "$runs")" ]]; then
    ok
else bad "rc1=$rc1 rc=$last_rc"; fi

begin "selftest-inactive: the inactive line is seen, the game is killed, exit 3"
make_fixture
STUB_GAME_MODE=inactive run_launcher set --mod-checkout "$checkout" --selftest-inactive --startup-sec 20
rd="$(the_run_dir)"
if [[ "$last_rc" == 3 ]] && out_has "selftest-inactive: inactive line seen=true, smoke lines=0" &&
    out_has "inactive-line-seen" && grep -qF -- "-ArgumentList '--mods-path Mods-smoke --no-terminal' -PassThru" "$stub_state/powershell.log" &&
    ! grep -q -- '--eef-smoke-run' "$stub_state/powershell.log" &&
    [[ "$(cat "$stub_state/kill.log")" == "$GAME_PID $GAME_CTIME" ]] && out_has "Safety comparison: OK" &&
    same_as_orig startup_preferences && same_as_orig ErrorLogs/SMAPI-latest.txt && [[ ! -e "$(journal_file)" ]] &&
    grep -q 'EEF smoke test inactive' "$rd/errorlogs/SMAPI-latest.txt"; then
    ok
else bad "rc=$last_rc"; fi

begin "selftest-inactive: a smoke line in the log gives exit 1"
make_fixture
STUB_GAME_MODE=inactive-smoke run_launcher set --mod-checkout "$checkout" --selftest-inactive --startup-sec 20
if [[ "$last_rc" == 1 ]] && out_has "selftest-inactive: inactive line seen=true, smoke lines=1" && out_has "Safety comparison: OK"; then ok; else bad "rc=$last_rc"; fi

begin "selftest-inactive: no inactive line within the startup cap gives exit 1"
make_fixture
STUB_GAME_MODE=inactive-noline run_launcher set --mod-checkout "$checkout" --selftest-inactive --startup-sec 2
if [[ "$last_rc" == 1 ]] && out_has "startup-timeout" && out_has "selftest-inactive: inactive line seen=false, smoke lines=0" &&
    [[ "$(cat "$stub_state/kill.log")" == "$GAME_PID $GAME_CTIME" ]] && out_has "Safety comparison: OK"; then
    ok
else bad "rc=$last_rc"; fi

begin "selftest-inactive: combined with --session, --profile or --lang refuses with exit 2 before anything"
make_fixture
rcs=""
for extra in "--session harness" "--profile main" "--lang ja"; do
    # shellcheck disable=SC2086
    run_launcher set --mod-checkout "$checkout" --selftest-inactive $extra
    out_has "refused: --selftest-inactive is one launch without smoke flags" || rcs+="x"
    rcs+="$last_rc"
done
if [[ "$rcs" == "222" ]] && [[ ! -s "$stub_state/dotnet.log" && ! -s "$stub_state/powershell.log" && ! -d "$state_dir" ]] &&
    [[ -z "$(ls -A "$runs")" ]]; then
    ok
else bad "codes=$rcs"; fi

begin "i18n: complete locales exit 0"
mkdir -p -- "$tmp_root/i18n-mod/i18n"
printf '{"a":"A","b":"B","c":"C"}\n' >"$tmp_root/i18n-mod/i18n/default.json"
printf '{"a":"x","b":"y","c":"z"}\n' >"$tmp_root/i18n-mod/i18n/ja.json"
printf '\xef\xbb\xbf{"a":"x","b":"y","c":"z","extra":"e"}\n' >"$tmp_root/i18n-mod/i18n/zh.json"
i18n_out="$("$script_dir/check-i18n.sh" "$tmp_root/i18n-mod")"; i18n_rc=$?
if [[ "$i18n_rc" == 0 && "$i18n_out" == $'ja: complete\nzh: complete' ]]; then ok; else bad "rc=$i18n_rc out=$i18n_out"; fi

begin "i18n: missing keys exit 1 with the exact list"
printf '{"b":"y"}\n' >"$tmp_root/i18n-mod/i18n/ja.json"
set +e; i18n_out="$("$script_dir/check-i18n.sh" "$tmp_root/i18n-mod")"; i18n_rc=$?; set -e
if [[ "$i18n_rc" == 1 && "$i18n_out" == $'ja: missing 2 keys: a, c\nzh: complete' ]]; then ok; else bad "rc=$i18n_rc out=$i18n_out"; fi

begin "i18n: malformed input exits 2"
printf '{"a": \n' >"$tmp_root/i18n-mod/i18n/ja.json"
set +e; "$script_dir/check-i18n.sh" "$tmp_root/i18n-mod" >/dev/null 2>&1; rc1=$?
"$script_dir/check-i18n.sh" "$tmp_root/no-such-mod" >/dev/null 2>&1; rc2=$?
printf '[1]\n' >"$tmp_root/i18n-mod/i18n/default.json"
"$script_dir/check-i18n.sh" "$tmp_root/i18n-mod" >/dev/null 2>&1; rc3=$?; set -e
if [[ "$rc1$rc2$rc3" == "222" ]]; then ok; else bad "codes=$rc1$rc2$rc3"; fi

begin "i18n: the launcher reports a FAIL, still launches every session, and exits 1"
make_fixture
printf '{"only":"x"}\n' >"$checkout/EideeEasyFishing/i18n/xx.json"
STUB_GAME_MODE=pass run_launcher set --mod-checkout "$checkout" --session harness --session harness
rd="$(the_run_dir)"
if [[ "$last_rc" == 1 && "$(grep -c 'Start-Process' "$stub_state/powershell.log")" == 2 ]] &&
    [[ "$(grep -c '^  i18n_keys_complete FAIL: ' "$tmp_root/last.out")" == 2 ]] && out_has "xx: missing" &&
    grep -q '^i18n_keys_complete FAIL$' "$rd/launcher-checks.txt" && grep -q '^i18n_keys_complete=FAIL: ' "$rd/result.txt" &&
    out_has "Safety comparison: OK"; then
    ok
else bad "rc=$last_rc"; fi

begin "i18n: a profile that expects the FAIL matches; one that expects PASS mismatches"
jq '.expected.i18n_keys_complete = "FAIL" | .expected.harness_language_applied = "SKIP"' "$repo_root/smoke/profiles/main.json" >"$tmp_root/i18n-fail-profile.json"
jq '.expected.i18n_keys_complete = "PASS" | .expected.harness_language_applied = "SKIP"' "$repo_root/smoke/profiles/main.json" >"$tmp_root/i18n-pass-profile.json"
make_fixture
STUB_GAME_MODE=pass STUB_STATUS_OVERRIDES="harness_language_applied=SKIP" \
    run_launcher set --mod-checkout "$checkout" --profile "$tmp_root/i18n-fail-profile.json" --session harness
rc1=$last_rc
out1="$(cat "$tmp_root/last.out")"
make_fixture
STUB_GAME_MODE=pass STUB_STATUS_OVERRIDES="harness_language_applied=SKIP" \
    run_launcher set --mod-checkout "$checkout" --profile "$tmp_root/i18n-pass-profile.json" --session harness
if [[ "$rc1" == 1 && "$out1" == *"as expected i18n_keys_complete: FAIL"* && "$out1" == *"profile: matches profile (4 checks as expected, 1 of them expected FAILs)"* ]] &&
    [[ "$last_rc" == 1 ]] && out_has "MISMATCH i18n_keys_complete: expected PASS, got FAIL"; then
    ok
else bad "rc1=$rc1 rc=$last_rc"; fi
rm -f -- "$checkout/EideeEasyFishing/i18n/xx.json"

begin "i18n: complete locales report PASS and keep exit 0"
make_fixture
STUB_GAME_MODE=pass run_launcher set --mod-checkout "$checkout" --session harness
want_line="  i18n_keys_complete PASS: $("$script_dir/check-i18n.sh" "$checkout/EideeEasyFishing" | paste -sd';' | sed 's/;/; /g')"
if [[ "$last_rc" == 0 ]] && grep -qxF -- "$want_line" "$tmp_root/last.out" && ! out_has "missing"; then ok; else bad "rc=$last_rc want=[$want_line]"; fi

begin "run: a stray save is reported first, not deleted, and stops the next session"
make_fixture
STUB_GAME_MODE=save run_launcher set --mod-checkout "$checkout" --session harness --session harness
if [[ "$last_rc" == 1 ]] && out_has "DIFFERENCES FOUND" && out_has "NOT repaired" &&
    [[ -f "$data/Saves/Farm_1/Farm_1_STRAY" ]] && out_has "SAFETY PROBLEMS" && out_has "not run (an earlier session stopped the run)" &&
    [[ -e "$(journal_file)" ]] && out_has "rm -- '$(journal_file)'"; then
    ok
else bad "rc=$last_rc"; fi

begin "run: another game process at restore time skips the restore and keeps the journal"
make_fixture
STUB_GAME_MODE=foreign run_launcher set --mod-checkout "$checkout" --session harness
rd="$(the_run_dir)"
if [[ "$last_rc" == 1 ]] && out_has "restore was SKIPPED" && out_has "scripts/smoke-run.sh --restore-pending" &&
    [[ "$(sms_journal_get "$(journal_file)" state)" == "restore-skipped" ]] && [[ -f "$rd/backup/settings/startup_preferences" ]] &&
    ! same_as_orig startup_preferences; then
    ok
else bad "rc=$last_rc"; fi

begin "run: the next run is refused while that game process still runs"
run_launcher set --mod-checkout "$checkout" --session harness
if [[ "$last_rc" == 2 ]] && out_has "an unfinished run" && out_has "is running" && ! same_as_orig startup_preferences; then ok; else bad "rc=$last_rc"; fi

begin "run: after it exits, the differing files refuse the next run with --restore-pending"
rm -f -- "$stub_state/procs/99999"
run_launcher set --mod-checkout "$checkout" --session harness
if [[ "$last_rc" == 2 ]] && out_has "is pending" && out_has "--restore-pending" && ! same_as_orig startup_preferences; then ok; else bad "rc=$last_rc"; fi

begin "run: --restore-pending restores the skipped run"
run_launcher set --restore-pending
if [[ "$last_rc" == 0 ]] && out_has "Restored run" && [[ ! -e "$(journal_file)" ]] &&
    same_as_orig startup_preferences && same_as_orig ErrorLogs/SMAPI-latest.txt; then
    ok
else bad "rc=$last_rc"; fi

begin "run: two sessions run one after another with their own run ids; exit is the worst"
make_fixture
STUB_GAME_MODE=pass STUB_GAME_MODE_SELFTEST=fail \
    run_launcher set --mod-checkout "$checkout" --session harness --session "selftest@$tmp_root/session-config.json"
ids="$(grep -oE -- "--eef-smoke-run-id [^ ']+" "$stub_state/powershell.log" | awk '{print $2}' | tr '\n' ' ')"
if [[ "$last_rc" == 1 && "$(grep -c 'Start-Process' "$stub_state/powershell.log")" == 2 ]] &&
    out_has "-s1: exit 0" && out_has "-s2: exit 1" &&
    [[ "$ids" =~ -s1\ .*-s2\  ]] && grep -q -- '--eef-smoke-run selftest ' "$stub_state/powershell.log" &&
    [[ "$(find "$runs" -mindepth 1 -maxdepth 1 -type d -name '*-s[12]' | wc -l)" == 2 ]]; then
    ok
else bad "rc=$last_rc ids=$ids"; fi

begin "prune: every session of the five newest invocations stays (function)"
make_fixture
sessions=(3 1 2 3 1 2)
for n in 1 2 3 4 5 6; do
    for ((k = 1; k <= sessions[n - 1]; k++)); do
        mkdir -p -- "$runs/2026110$n-000000-0000000$n-s$k"
    done
done
mkdir -p -- "$runs/notes" "$runs/2026110$((0))-000000-00000000-s1"
: >"$runs/.lock"
sms_prune_runs "$runs" 5 "20261100-000000-00000000-s1"
left="$(find "$runs" -mindepth 1 -maxdepth 1 -type d -name '2026110*' -printf '%f\n' | LC_ALL=C sort | tr '\n' ' ')"
want="20261100-000000-00000000-s1 20261102-000000-00000002-s1 20261103-000000-00000003-s1 20261103-000000-00000003-s2 "
want+="20261104-000000-00000004-s1 20261104-000000-00000004-s2 20261104-000000-00000004-s3 20261105-000000-00000005-s1 "
want+="20261106-000000-00000006-s1 20261106-000000-00000006-s2 "
if [[ "$left" == "$want" && -d "$runs/notes" && -e "$runs/.lock" ]]; then ok; else bad "left=[$left]"; fi

begin "run: the sessions of the five newest invocations are kept, the current one included"
make_fixture
sessions=(3 1 2 3 2)
for n in 1 2 3 4 5; do
    for ((k = 1; k <= sessions[n - 1]; k++)); do
        mkdir -p -- "$runs/2026110$n-000000-0000000$n-s$k"
    done
done
mkdir -p -- "$runs/notes"
STUB_GAME_MODE=pass run_launcher set --mod-checkout "$checkout" --session harness --session harness
oldest="$(find "$runs" -mindepth 1 -maxdepth 1 -type d -name '20261101-*' | wc -l)"
kept_old="$(find "$runs" -mindepth 1 -maxdepth 1 -type d -name '2026110[2-5]-*' | wc -l)"
this_run="$(find "$runs" -mindepth 1 -maxdepth 1 -type d -name "$(date +%Y%m%d)-*-s[12]" | wc -l)"
if [[ "$last_rc" == 0 && "$oldest" == 0 && "$kept_old" == 8 && "$this_run" == 2 && -d "$runs/notes" ]]; then
    ok
else bad "rc=$last_rc oldest=$oldest kept_old=$kept_old this_run=$this_run"; fi

# ---------------------------------------------------------------------------
echo
echo "smoke-run offline tests: $passes passed, $failures failed"
(( failures == 0 ))
