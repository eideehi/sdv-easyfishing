# Data-safety functions shared by scripts/smoke-run.sh and scripts/test-smoke-run.sh.
#
# Every function takes the directories it works on as arguments and resolves no
# user path by itself (sms_resolve_data_dir is the one exception and honors the
# test override), so the tests can run them against temporary directories.
#
# Windows processes are read with tasklist.exe and powershell.exe and killed
# through powershell.exe; both are looked up through PATH, which lets the tests
# replace them.

# The game's settings files in %APPDATA%\StardewValley that a launch may rewrite.
SMS_SETTINGS_FILES=(startup_preferences default_options)

# SMAPI settings for the isolated mods folder: no update checks, no console input loop.
SMS_MODS_SMOKE_CONFIG='{"CheckForUpdates":false,"ListenForConsoleInput":false}'

# The entries Mods-smoke may hold.
SMS_MODS_SMOKE_ALLOWED=("f SMAPI-config.json" "d EideeEasyFishing" "d EideeEasyFishing.SmokeTest")

# How long sms_kill_owned waits for the killed process to disappear.
SMS_KILL_WAIT_SEC=30

# Prints the key of a game install: a hash of the device and inode of the
# folder, so every spelling of the path (symlinks, "..", trailing slashes)
# gives the same key.
sms_game_key() {
    local identity
    identity="$(stat -L -c '%d:%i' -- "$1")" || return 1
    printf '%s' "$identity" | sha256sum | cut -c1-16
}

# Runs a PowerShell command with UTF-8 output and prints its last output line.
sms_powershell() {
    local out
    out="$(timeout -k 2s 15s powershell.exe -NoProfile -NonInteractive -Command \
        "[Console]::OutputEncoding = [Text.Encoding]::UTF8; $1" 9>&- </dev/null 2>/dev/null | tr -d '\r')" || return 1
    [[ -n "$out" ]] || return 1
    tail -n 1 <<<"$out"
}

# ---------------------------------------------------------------------------
# Windows processes
# ---------------------------------------------------------------------------

# Prints the whole tasklist.exe CSV listing. A listing that worked always has
# rows (the system's own processes), so one without any is a failed call.
sms_tasklist_rows() {
    local rows
    rows="$(timeout -k 2s 5s tasklist.exe /FO CSV /NH 2>/dev/null)" || return 1
    rows="${rows//$'\r'/}"
    LC_ALL=C grep -aq '^"[^"]*","[0-9][0-9]*"' <<<"$rows" || return 1
    printf '%s\n' "$rows"
}

# Prints "<pid> <image>" for every running Stardew Valley or SMAPI process.
# Returns 1 when the process list cannot be read.
sms_game_processes() {
    local rows line image
    rows="$(sms_tasklist_rows)" || return 1
    while IFS= read -r line; do
        [[ "$line" =~ ^\"([^\"]*)\",\"([0-9]+)\" ]] || continue
        image="${BASH_REMATCH[1]}"
        case "${image,,}" in
            "stardewmoddingapi.exe" | "stardew valley.exe")
                printf '%s %s\n' "${BASH_REMATCH[2]}" "$image"
                ;;
        esac
    done <<<"$rows"
}

# Prints absent or present for a game process with the given PID by tasklist
# alone, or unknown. Only "absent" is a decision: a PID that is not listed
# cannot be the owned process. "present" still needs sms_owned_state.
sms_pid_listed() {
    local pid="${1:-}" procs
    if [[ ! "$pid" =~ ^[0-9]+$ ]]; then
        echo absent
        return 0
    fi
    if ! procs="$(sms_game_processes)"; then
        echo unknown
        return 0
    fi
    if grep -q "^$pid " <<<"$procs"; then echo present; else echo absent; fi
}

# Prints "START <filetime>" (creation time as a UTC file time) for a running
# process, or "NONE". Returns 1 when PowerShell gives no usable answer.
sms_process_start_time() {
    local pid="$1" out
    [[ "$pid" =~ ^[0-9]+$ ]] || return 1
    out="$(sms_powershell "\$p = Get-Process -Id $pid -ErrorAction SilentlyContinue; if (\$p) { 'START ' + \$p.StartTime.ToFileTimeUtc() } else { 'NONE' }")" || return 1
    [[ "$out" =~ ^(START\ [0-9]+|NONE)$ ]] || return 1
    printf '%s\n' "$out"
}

# Prints running, absent or unknown for the owned process, identified by its
# Windows PID and creation time. running needs both to match; a listed PID
# whose creation time differs is another process, so the owned one is absent.
sms_owned_state() {
    local pid="${1:-}" ctime="${2:-}" listed start
    listed="$(sms_pid_listed "$pid")"
    if [[ "$listed" != "present" ]]; then
        echo "$listed"
        return 0
    fi
    if [[ -z "$ctime" ]]; then
        echo unknown
        return 0
    fi
    if ! start="$(sms_process_start_time "$pid")"; then
        echo unknown
        return 0
    fi
    if [[ "$start" == "START $ctime" ]]; then echo running; else echo absent; fi
}

# Prints the game processes other than the owned one (empty: none). Returns 1
# when the process list cannot be read.
sms_other_game_processes() {
    local pid="${1:-}" ctime="${2:-}" procs
    procs="$(sms_game_processes)" || return 1
    if [[ -n "$pid" ]] && grep -q "^$pid " <<<"$procs" && [[ "$(sms_owned_state "$pid" "$ctime")" == "running" ]]; then
        procs="$(grep -v "^$pid " <<<"$procs" || true)"
    fi
    printf '%s' "$procs"
}

# Kills the owned process in one PowerShell call that opens the process once,
# compares its creation time through that handle and terminates it through the
# same handle, so a reused PID is never targeted. Process.Kill() of .NET
# Framework 4 has no tree overload; SMAPI hosts the game in its own process.
# After a kill, waits (bounded) until the PID is gone. Returns 0 when the owned
# process is gone (or the PID now belongs to another process), 1 when it may
# still run (kill failed, unknown answer, or still listed after the wait).
sms_kill_owned() {
    local pid="$1" ctime="$2" started answer state
    [[ "$pid" =~ ^[0-9]+$ ]] || return 0
    [[ "$ctime" =~ ^[0-9]+$ ]] || return 1
    answer="$(sms_powershell "\$p = Get-Process -Id $pid -ErrorAction SilentlyContinue; if (-not \$p) { 'GONE' } else { try { \$null = \$p.Handle; if (\$p.StartTime.ToFileTimeUtc() -ne [long]$ctime) { 'MISMATCH' } else { \$p.Kill(); 'KILLED' } } catch { 'KILLFAILED' } }")" || answer=""
    case "$answer" in
        GONE | MISMATCH) return 0 ;;
        KILLED) ;;
        *)
            echo "kill of PID $pid failed (PowerShell answered: ${answer:-nothing})" >&2
            return 1
            ;;
    esac
    started=$SECONDS
    while true; do
        state="$(sms_owned_state "$pid" "$ctime")"
        [[ "$state" == "absent" ]] && return 0
        (( SECONDS - started >= SMS_KILL_WAIT_SEC )) && return 1
        sleep 1
    done
}

# ---------------------------------------------------------------------------
# Paths
# ---------------------------------------------------------------------------

# Prints the game's data folder (the Windows ApplicationData known folder plus
# StardewValley) as a WSL path. EEF_SMOKE_TEST_STARDEW_DATA_DIR replaces it for
# the offline tests.
sms_resolve_data_dir() {
    if [[ -n "${EEF_SMOKE_TEST_STARDEW_DATA_DIR:-}" ]]; then
        [[ -d "$EEF_SMOKE_TEST_STARDEW_DATA_DIR" ]] || return 1
        printf '%s\n' "$EEF_SMOKE_TEST_STARDEW_DATA_DIR"
        return 0
    fi
    local win unix
    win="$(sms_powershell "[Environment]::GetFolderPath('ApplicationData')")" || return 1
    [[ "$win" =~ ^[A-Za-z]:\\ ]] || return 1
    unix="$(wslpath -u "$win" 2>/dev/null)" || return 1
    [[ -d "$unix/StardewValley" ]] || return 1
    printf '%s\n' "$unix/StardewValley"
}

# Refuses a data folder, Saves or ErrorLogs that is a symbolic link or junction
# (or resolves elsewhere). Prints the problem and returns 1.
sms_check_data_dir() {
    local data_dir="$1" path real
    for path in "$data_dir" "$data_dir/Saves" "$data_dir/ErrorLogs"; do
        if [[ -L "$path" ]]; then
            echo "$path is a symbolic link or junction"
            return 1
        fi
        [[ -e "$path" ]] || continue
        real="$(realpath -e -- "$path")" || { echo "cannot resolve $path"; return 1; }
        if [[ "$real" != "$path" ]]; then
            echo "$path resolves to $real"
            return 1
        fi
    done
    return 0
}

# Checks <game_dir>/Mods-smoke: absent (it is created at install), or a real
# directory inside the game dir holding only the allowed entries. Prints the
# problem and returns 1 otherwise.
sms_validate_mods_smoke() {
    local game_dir="$1" ms="$1/Mods-smoke" real game_real listing entry allowed ok
    if [[ -L "$ms" ]]; then
        echo "$ms is a symbolic link or junction, not a real directory"
        return 1
    fi
    [[ -e "$ms" ]] || return 0
    if [[ ! -d "$ms" ]]; then
        echo "$ms is not a directory"
        return 1
    fi
    game_real="$(realpath -e -- "$game_dir")" || { echo "cannot resolve $game_dir"; return 1; }
    real="$(realpath -e -- "$ms")" || { echo "cannot resolve $ms"; return 1; }
    if [[ "$real" != "$game_real/Mods-smoke" ]]; then
        echo "$ms resolves to $real, outside the game directory"
        return 1
    fi
    listing="$(find "$ms" -mindepth 1 -maxdepth 1 -printf '%y %f\n')" || { echo "cannot list $ms"; return 1; }
    while IFS= read -r entry; do
        [[ -n "$entry" ]] || continue
        ok=0
        for allowed in "${SMS_MODS_SMOKE_ALLOWED[@]}"; do
            [[ "$entry" == "$allowed" ]] && ok=1
        done
        if (( ok == 0 )); then
            echo "$ms holds an unexpected entry (type ${entry%% *}): ${entry#* }"
            return 1
        fi
    done <<<"$listing"
    return 0
}

# Prints the build inputs in the mod project directory (EideeEasyFishing/) and
# at the checkout root that differ from main: committed (main...HEAD) or
# uncommitted (staged, unstaged or untracked). Other folders, such as smoke/,
# are not build inputs of the mod. The branch is looked up by its exact ref
# because Git prefers a tag with the same name. Returns 0 with no output when
# nothing differs, 2 when git cannot tell.
sms_changed_build_inputs() {
    local checkout="$1" base committed uncommitted pattern
    local -a specs=()
    for pattern in '*.csproj' '*.props' '*.targets' 'Directory.Build.*' 'NuGet.config' 'global.json'; do
        specs+=(":(glob,icase)$pattern" ":(glob,icase)EideeEasyFishing/**/$pattern")
    done
    base="$(git -C "$checkout" show-ref --verify --hash refs/heads/main 2>/dev/null)" || return 2
    committed="$(git -C "$checkout" diff --name-only "$base...HEAD" -- "${specs[@]}")" || return 2
    uncommitted="$(git -C "$checkout" status --porcelain --untracked-files=all -- "${specs[@]}")" || return 2
    if [[ -n "$committed" ]]; then
        sed 's/^/committed since main: /' <<<"$committed"
    fi
    if [[ -n "$uncommitted" ]]; then
        sed 's/^/uncommitted: /' <<<"$uncommitted"
    fi
    return 0
}

# ---------------------------------------------------------------------------
# Snapshots
# ---------------------------------------------------------------------------

# Writes a sorted recursive listing of <root> to <out>: one line per entry,
# with the sha256 of every regular file's content and the target of every link.
# A missing root is recorded as "absent".
sms_snapshot_tree() {
    local root="$1" out="$2" tmp="$2.tmp"
    if [[ ! -e "$root" && ! -L "$root" ]]; then
        printf 'absent\n' >"$out" || return 1
        return 0
    fi
    if [[ -L "$root" || ! -d "$root" ]]; then
        printf 'not-a-directory\n' >"$out" || return 1
        return 0
    fi
    (
        set -o pipefail
        cd -- "$root" || exit 1
        find . -mindepth 1 \( -type l -printf 'l %P -> %l\n' \) -o \( ! -type f -printf '%y %P\n' \) || exit 1
        find . -mindepth 1 -type f -print0 | LC_ALL=C sort -z | xargs -0 -r sha256sum -- | sed 's/^/f /' || exit 1
    ) >"$tmp" || { rm -f -- "$tmp"; return 1; }
    LC_ALL=C sort -- "$tmp" >"$out" || { rm -f -- "$tmp"; return 1; }
    rm -f -- "$tmp"
}

# Writes the sorted top-level entries of <root> (type and name) to <out>.
sms_snapshot_top() {
    local root="$1" out="$2" listing
    if [[ ! -e "$root" && ! -L "$root" ]]; then
        printf 'absent\n' >"$out" || return 1
        return 0
    fi
    listing="$(find "$root" -mindepth 1 -maxdepth 1 -printf '%y %f\n')" || return 1
    printf '%s\n' "$listing" | LC_ALL=C sort >"$out"
}

# Writes the Mods/ top-level listing and the Mods/EideeEasyFishing file hashes
# of <game_dir> into <dir> as mods-top.txt and mods-eef.txt.
sms_snapshot_mods() {
    local game_dir="$1" dir="$2"
    mkdir -p -- "$dir" || return 1
    sms_snapshot_top "$game_dir/Mods" "$dir/mods-top.txt" || return 1
    sms_snapshot_tree "$game_dir/Mods/EideeEasyFishing" "$dir/mods-eef.txt" || return 1
}

# Prints "<sha256> <name>" or "absent <name>" for each settings file in <data_dir>.
sms_settings_hashes() {
    local data_dir="$1" name sum
    for name in "${SMS_SETTINGS_FILES[@]}"; do
        if [[ -L "$data_dir/$name" || ( -e "$data_dir/$name" && ! -f "$data_dir/$name" ) ]]; then
            printf 'not-a-file %s\n' "$name"
        elif [[ -f "$data_dir/$name" ]]; then
            sum="$(sha256sum -- "$data_dir/$name" | cut -c1-64)" || return 1
            printf '%s %s\n' "$sum" "$name"
        else
            printf 'absent %s\n' "$name"
        fi
    done
}

# Prints the names of the regular files directly inside <dir>, sorted.
sms_list_files() {
    local dir="$1" listing
    [[ -d "$dir" ]] || return 0
    listing="$(find "$dir" -mindepth 1 -maxdepth 1 -type f -printf '%f\n')" || return 1
    [[ -n "$listing" ]] || return 0
    printf '%s\n' "$listing" | LC_ALL=C sort
}

# Takes the pre-run snapshots of <data_dir> (%APPDATA%\StardewValley) and the
# backup copies of the settings and ErrorLogs files into <run_dir>/snapshots
# and <run_dir>/backup. Every copy is compared with its source. Returns 1 on
# any failure; the caller must then refuse the run before arming the restore.
sms_backup_session() {
    local data_dir="$1" run_dir="$2" snap="$2/snapshots" bak="$2/backup" name
    mkdir -p -- "$snap" "$bak/settings" "$bak/errorlogs" || return 1
    [[ -w "$snap" && -w "$bak/settings" && -w "$bak/errorlogs" ]] || return 1
    sms_snapshot_tree "$data_dir/Saves" "$snap/saves.txt" || return 1
    sms_snapshot_top "$data_dir" "$snap/data-top.txt" || return 1
    sms_settings_hashes "$data_dir" >"$snap/settings.txt" || return 1
    for name in "${SMS_SETTINGS_FILES[@]}"; do
        if [[ -L "$data_dir/$name" || ( -e "$data_dir/$name" && ! -f "$data_dir/$name" ) ]]; then
            return 1
        fi
        if [[ -f "$data_dir/$name" ]]; then
            cp --preserve=timestamps -- "$data_dir/$name" "$bak/settings/$name" || return 1
            cmp -s -- "$data_dir/$name" "$bak/settings/$name" || return 1
        fi
    done
    sms_snapshot_tree "$data_dir/ErrorLogs" "$snap/errorlogs.txt" || return 1
    sms_list_files "$data_dir/ErrorLogs" >"$snap/errorlogs-files.txt" || return 1
    while IFS= read -r name; do
        [[ -n "$name" ]] || continue
        cp --preserve=timestamps -- "$data_dir/ErrorLogs/$name" "$bak/errorlogs/$name" || return 1
        cmp -s -- "$data_dir/ErrorLogs/$name" "$bak/errorlogs/$name" || return 1
    done <"$snap/errorlogs-files.txt"
    return 0
}

# ---------------------------------------------------------------------------
# Recovery journal: one "key=value" per line, split on the first "=" only (a
# value may contain "="); a key may repeat.
# ---------------------------------------------------------------------------

# Prints the first value of <key>.
sms_journal_get() {
    local journal="$1" key="$2" line
    while IFS= read -r line || [[ -n "$line" ]]; do
        if [[ "$line" == *=* && "${line%%=*}" == "$key" ]]; then
            printf '%s\n' "${line#*=}"
            return 0
        fi
    done <"$journal"
    return 0
}

# Prints every value of <key>, one per line.
sms_journal_values() {
    local journal="$1" key="$2" line
    while IFS= read -r line || [[ -n "$line" ]]; do
        if [[ "$line" == *=* && "${line%%=*}" == "$key" ]]; then
            printf '%s\n' "${line#*=}"
        fi
    done <"$journal"
    return 0
}

# Replaces (or adds) the single-valued <key> through a temporary file and a rename.
sms_journal_set() {
    local journal="$1" key="$2" value="$3" line found=0
    [[ "$value" != *$'\n'* ]] || return 1
    {
        while IFS= read -r line || [[ -n "$line" ]]; do
            if [[ "$line" == *=* && "${line%%=*}" == "$key" ]]; then
                printf '%s=%s\n' "$key" "$value"
                found=1
            else
                printf '%s\n' "$line"
            fi
        done <"$journal"
        (( found == 1 )) || printf '%s=%s\n' "$key" "$value"
    } >"$journal.tmp" || return 1
    mv -f -- "$journal.tmp" "$journal"
}

# Writes a new journal in state "launching" for a run whose backup in
# <run_dir> has succeeded. The PID and creation time are added once known.
sms_journal_create() {
    local journal="$1" run_id="$2" run_dir="$3" data_dir="$4" game_dir="$5" mods_baseline="$6" name
    local value
    for value in "$run_id" "$run_dir" "$data_dir" "$game_dir" "$mods_baseline"; do
        [[ "$value" != *$'\n'* ]] || return 1
    done
    {
        printf 'version=1\n'
        printf 'state=launching\n'
        printf 'run_id=%s\n' "$run_id"
        printf 'run_dir=%s\n' "$run_dir"
        printf 'backup_dir=%s\n' "$run_dir/backup"
        printf 'data_dir=%s\n' "$data_dir"
        printf 'game_dir=%s\n' "$game_dir"
        printf 'mods_baseline=%s\n' "$mods_baseline"
        printf 'pid=\n'
        printf 'ctime=\n'
        while IFS= read -r name; do
            [[ -n "$name" ]] && printf 'prelog=%s\n' "$name"
        done <"$run_dir/snapshots/errorlogs-files.txt"
    } >"$journal.tmp" || return 1
    mv -f -- "$journal.tmp" "$journal"
}

# Records the owned process in the journal and moves it to state "active".
sms_journal_record_process() {
    local journal="$1" pid="$2" ctime="$3"
    sms_journal_set "$journal" pid "$pid" || return 1
    sms_journal_set "$journal" ctime "$ctime" || return 1
    sms_journal_set "$journal" state active
}

# ---------------------------------------------------------------------------
# Collect, restore, compare
# ---------------------------------------------------------------------------

# Copies the smoke mod's output folder of the run into <run_dir>/out (or out.2,
# out.3, ... when an earlier copy is there, so nothing archived is overwritten).
sms_collect_out() {
    local game_dir="$1" run_id="$2" run_dir="$3" dest
    local src="$game_dir/Mods-smoke/EideeEasyFishing.SmokeTest/out/$run_id"
    [[ -d "$src" ]] || return 0
    dest="$(sms_free_name "$run_dir" out)"
    # Publish a summary only after the whole run (including screenshots) was copied.
    local staging
    staging="$(mktemp -d -- "$run_dir/out.partial.XXXXXX")" || return 1
    cp -r -- "$src/." "$staging/" || return 1
    mv -T -- "$staging" "$run_dir/$dest"
}

# Picks a free destination name in <dir> for <name>.
sms_free_name() {
    local dir="$1" name="$2" n=1 candidate="$2"
    while [[ -e "$dir/$candidate" ]]; do
        n=$((n + 1))
        candidate="$name.$n"
    done
    printf '%s\n' "$candidate"
}

# Copies, without restoring anything, the run's ErrorLogs files into
# <run_dir>/errorlogs: new SMAPI-* files and pre-run files that now differ
# from the backup.
sms_copy_run_logs() {
    local data_dir="$1" run_dir="$2" backup_dir="$3"
    shift 3
    local -A pre=()
    local name logs="$data_dir/ErrorLogs" dest
    for name in "$@"; do pre[$name]=1; done
    mkdir -p -- "$run_dir/errorlogs" || return 1
    while IFS= read -r name; do
        [[ -n "$name" ]] || continue
        if [[ -z "${pre[$name]:-}" && "$name" != SMAPI-* ]]; then
            continue
        fi
        if [[ -z "${pre[$name]:-}" ]] || ! cmp -s -- "$backup_dir/errorlogs/$name" "$logs/$name"; then
            dest="$(sms_free_name "$run_dir/errorlogs" "$name")"
            cp --preserve=timestamps -- "$logs/$name" "$run_dir/errorlogs/$dest" || return 1
        fi
    done < <(sms_list_files "$logs")
}

# Restores the user's files in <data_dir> from <backup_dir>. Only these writes
# happen: SMAPI-* files in ErrorLogs that did not exist before the run are
# moved into <run_dir>/errorlogs; pre-run ErrorLogs files the run changed are
# copied there and then restored; pre-run files the run removed are put back;
# settings files that changed are copied into <run_dir>/settings-replaced and
# then restored from their backups, and a settings file that did not exist
# before the run is moved into <run_dir>/settings-created. Any other
# new file is left for the comparison to report. Arguments after the third are
# the pre-run ErrorLogs file names.
sms_restore_user_files() {
    local data_dir="$1" run_dir="$2" backup_dir="$3"
    shift 3
    local -A pre=()
    local name logs="$data_dir/ErrorLogs" dest failed=0
    for name in "$@"; do pre[$name]=1; done
    mkdir -p -- "$run_dir/errorlogs" || return 1

    if [[ -d "$logs" ]]; then
        while IFS= read -r name; do
            [[ -n "$name" ]] || continue
            if [[ -z "${pre[$name]:-}" ]]; then
                [[ "$name" == SMAPI-* ]] || continue
                dest="$(sms_free_name "$run_dir/errorlogs" "$name")"
                mv -- "$logs/$name" "$run_dir/errorlogs/$dest" || failed=1
            elif ! cmp -s -- "$backup_dir/errorlogs/$name" "$logs/$name"; then
                dest="$(sms_free_name "$run_dir/errorlogs" "$name")"
                if ! cp --preserve=timestamps -- "$logs/$name" "$run_dir/errorlogs/$dest"; then
                    # Keep the current log for a retry if its archive couldn't be written.
                    failed=1
                    continue
                fi
                cp --preserve=timestamps -- "$backup_dir/errorlogs/$name" "$logs/$name" || failed=1
            fi
        done < <(sms_list_files "$logs")
    fi
    for name in "$@"; do
        if [[ ! -e "$logs/$name" ]]; then
            mkdir -p -- "$logs" || { failed=1; continue; }
            cp --preserve=timestamps -- "$backup_dir/errorlogs/$name" "$logs/$name" || failed=1
        fi
    done
    # An ErrorLogs folder the run created is removed once it is empty.
    if [[ -d "$logs" && "$(head -n 1 -- "$run_dir/snapshots/errorlogs.txt" 2>/dev/null)" == "absent" ]]; then
        rmdir -- "$logs" 2>/dev/null || true
    fi

    for name in "${SMS_SETTINGS_FILES[@]}"; do
        if [[ -L "$data_dir/$name" || ( -e "$data_dir/$name" && ! -f "$data_dir/$name" ) ]]; then
            failed=1
            continue
        fi
        if [[ -f "$backup_dir/settings/$name" ]]; then
            if ! cmp -s -- "$backup_dir/settings/$name" "$data_dir/$name"; then
                if [[ -f "$data_dir/$name" ]]; then
                    # After an interrupted run these can be settings the user changed later.
                    dest="$(sms_free_name "$run_dir/settings-replaced" "$name")"
                    if ! mkdir -p -- "$run_dir/settings-replaced" ||
                        ! cp --preserve=timestamps -- "$data_dir/$name" "$run_dir/settings-replaced/$dest"; then
                        failed=1
                        continue
                    fi
                fi
                cp --preserve=timestamps -- "$backup_dir/settings/$name" "$data_dir/$name" || failed=1
            fi
        elif [[ -f "$data_dir/$name" ]] && grep -qx "absent $name" "$run_dir/snapshots/settings.txt"; then
            mkdir -p -- "$run_dir/settings-created" || { failed=1; continue; }
            dest="$(sms_free_name "$run_dir/settings-created" "$name")"
            mv -- "$data_dir/$name" "$run_dir/settings-created/$dest" || failed=1
        fi
    done
    (( failed == 0 ))
}

# Compares the state after the run with the pre-run snapshots and writes
# <run_dir>/comparison.txt. Areas: the Mods/ top-level listing and the
# Mods/EideeEasyFishing hashes (against <mods_baseline>), the Saves list and
# content hashes, the %APPDATA%\StardewValley top-level inventory, the settings
# file hashes, the ErrorLogs files and hashes, and the owned process being
# gone. The report goes to <run_dir>/<report name> (default comparison.txt).
# Returns 0 when everything matches, 1 otherwise (differences first).
sms_compare_session() {
    local data_dir="$1" game_dir="$2" run_dir="$3" mods_baseline="$4" pid="${5:-}" ctime="${6:-}"
    local snap="$run_dir/snapshots" after="$run_dir/snapshots/after" report="$run_dir/${7:-comparison.txt}"
    local details="$run_dir/comparison.details" state
    local -a differ=()
    mkdir -p -- "$after" || return 1
    : >"$details"

    sms_compare_one() {
        # $1 area, $2 before file, $3 after file
        if ! diff -u --label "before: $1" --label "after: $1" -- "$2" "$3" >>"$details" 2>&1; then
            differ+=("$1")
        fi
    }

    if sms_snapshot_mods "$game_dir" "$after"; then
        sms_compare_one "Mods top-level listing" "$mods_baseline/mods-top.txt" "$after/mods-top.txt"
        sms_compare_one "Mods/EideeEasyFishing files" "$mods_baseline/mods-eef.txt" "$after/mods-eef.txt"
    else
        differ+=("Mods (snapshot failed)")
    fi
    if sms_snapshot_tree "$data_dir/Saves" "$after/saves.txt"; then
        sms_compare_one "Saves" "$snap/saves.txt" "$after/saves.txt"
    else
        differ+=("Saves (snapshot failed)")
    fi
    if sms_snapshot_top "$data_dir" "$after/data-top.txt"; then
        sms_compare_one "StardewValley data folder top level" "$snap/data-top.txt" "$after/data-top.txt"
    else
        differ+=("StardewValley data folder (snapshot failed)")
    fi
    if sms_settings_hashes "$data_dir" >"$after/settings.txt"; then
        sms_compare_one "settings files" "$snap/settings.txt" "$after/settings.txt"
    else
        differ+=("settings files (hash failed)")
    fi
    if sms_snapshot_tree "$data_dir/ErrorLogs" "$after/errorlogs.txt"; then
        sms_compare_one "ErrorLogs" "$snap/errorlogs.txt" "$after/errorlogs.txt"
    else
        differ+=("ErrorLogs (snapshot failed)")
    fi
    if [[ -n "$pid" ]]; then
        state="$(sms_owned_state "$pid" "$ctime")"
        if [[ "$state" != "absent" ]]; then
            differ+=("owned process $pid ($state)")
        fi
    fi
    unset -f sms_compare_one

    {
        if (( ${#differ[@]} == 0 )); then
            echo "Safety comparison: OK (Mods, Saves, StardewValley folder, settings, ErrorLogs, owned process)"
        else
            echo "Safety comparison: DIFFERENCES FOUND"
            printf '  - %s\n' "${differ[@]}"
            if printf '%s\n' "${differ[@]}" | grep -q '^Saves'; then
                echo "  The Saves difference is NOT repaired: nothing in Saves was deleted or changed by the launcher."
                echo "  Review it before the game runs again (Saves is synced by Steam Cloud)."
            fi
            echo
            cat -- "$details"
        fi
    } >"$report"
    rm -f -- "$details"
    (( ${#differ[@]} == 0 ))
}

# Finishes the run recorded in <journal>: checks that its owned process is
# gone, collects the smoke output, restores the user's files unless another
# game process is running, compares, and removes the journal after a
# completed restore. Return codes:
#   0  restored, everything matches; the journal is removed
#   1  restored, differences found (see <run_dir>/comparison.txt); the journal
#      is kept until the user reviews them (a Saves or Mods difference is
#      never repaired)
#   10 the owned process is still running (nothing done, journal kept)
#   11 the owned process state cannot be read (nothing done, journal kept)
#   12 another game process is running or the process list is unreadable:
#      restore skipped, journal kept with state=restore-skipped, backups kept
#   13 the restore, output collection or journal removal failed (journal kept)
sms_finish_from_journal() {
    local journal="$1"
    local run_id run_dir backup_dir data_dir game_dir mods_baseline pid ctime state others attempt
    local -a prelogs=()
    run_id="$(sms_journal_get "$journal" run_id)"
    run_dir="$(sms_journal_get "$journal" run_dir)"
    backup_dir="$(sms_journal_get "$journal" backup_dir)"
    data_dir="$(sms_journal_get "$journal" data_dir)"
    game_dir="$(sms_journal_get "$journal" game_dir)"
    mods_baseline="$(sms_journal_get "$journal" mods_baseline)"
    pid="$(sms_journal_get "$journal" pid)"
    ctime="$(sms_journal_get "$journal" ctime)"
    mapfile -t prelogs < <(sms_journal_values "$journal" prelog)

    if [[ -n "$pid" ]]; then
        state="$(sms_owned_state "$pid" "$ctime")"
        [[ "$state" == "running" ]] && return 10
        [[ "$state" == "unknown" ]] && return 11
    fi

    local collected=yes
    if ! sms_collect_out "$game_dir" "$run_id" "$run_dir"; then
        echo "error: could not copy the smoke output of run $run_id" >&2
        collected=no
    fi

    # A failed listing is retried a few times before the restore is skipped.
    for attempt in 1 2 3; do
        if others="$(sms_other_game_processes)"; then
            break
        fi
        others="unknown (tasklist.exe failed)"
        sleep 1
    done
    if [[ -n "$others" ]]; then
        sms_copy_run_logs "$data_dir" "$run_dir" "$backup_dir" "${prelogs[@]}" || true
        sms_compare_session "$data_dir" "$game_dir" "$run_dir" "$mods_baseline" "$pid" "$ctime" || true
        printf 'Restore skipped because another game process is running: %s\n' "$(tr '\n' ';' <<<"$others")" >>"$run_dir/comparison.txt"
        sms_journal_set "$journal" state restore-skipped || true
        return 12
    fi

    if ! sms_restore_user_files "$data_dir" "$run_dir" "$backup_dir" "${prelogs[@]}"; then
        sms_compare_session "$data_dir" "$game_dir" "$run_dir" "$mods_baseline" "$pid" "$ctime" || true
        return 13
    fi
    sms_compare_session "$data_dir" "$game_dir" "$run_dir" "$mods_baseline" "$pid" "$ctime" || return 1
    [[ "$collected" == yes ]] || return 13
    rm -f -- "$journal" || return 13
    return 0
}

# Handles a journal left by an earlier invocation, without restoring anything:
# refuses while any game process runs; otherwise runs the full comparison
# (Mods, Saves, data folder, settings, ErrorLogs, owned process) against that
# run's snapshots into <run_dir>/recovery-comparison.txt and prints it. Only
# state "active" with no difference clears the journal; "launching" never does,
# since it cannot tell whether a launch was still on its way. Return codes:
#   0  state active and no difference; the journal was removed
#   1  a difference, or state other than active (printed); journal kept
#   2  a Stardew Valley or SMAPI process is running, or the list is unreadable
sms_recovery_check() {
    local journal="$1" run_dir data_dir game_dir mods_baseline pid ctime state procs rc=0
    run_dir="$(sms_journal_get "$journal" run_dir)"
    data_dir="$(sms_journal_get "$journal" data_dir)"
    game_dir="$(sms_journal_get "$journal" game_dir)"
    mods_baseline="$(sms_journal_get "$journal" mods_baseline)"
    pid="$(sms_journal_get "$journal" pid)"
    ctime="$(sms_journal_get "$journal" ctime)"
    state="$(sms_journal_get "$journal" state)"
    if ! procs="$(sms_game_processes)" || [[ -n "$procs" ]]; then
        return 2
    fi
    sms_compare_session "$data_dir" "$game_dir" "$run_dir" "$mods_baseline" "$pid" "$ctime" recovery-comparison.txt || rc=1
    cat -- "$run_dir/recovery-comparison.txt" 2>/dev/null || echo "(no comparison report in $run_dir)"
    if [[ "$state" != "active" ]]; then
        echo "The journal is in state '$state': the launch of that run may not have been recorded, so it is not cleared automatically."
        rc=1
    fi
    if (( rc == 0 )); then
        # A failed collection must be retried before the next install clears Mods-smoke.
        if [[ ! -d "$run_dir/out" ]]; then
            sms_collect_out "$game_dir" "$(sms_journal_get "$journal" run_id)" "$run_dir" || return 1
        fi
        rm -f -- "$journal" || return 1
    fi
    return "$rc"
}

# ---------------------------------------------------------------------------
# Install and results
# ---------------------------------------------------------------------------

# Installs exactly the two mods into <game_dir>/Mods-smoke: the mod under test
# (DLL and PDB from <mod_build>, manifest.json and i18n/ from <mod_project>)
# and the smoke mod (DLL and PDB from <smoke_build>, manifest.json from
# <smoke_project>). The mod's config.json is reset; <config> (optional) becomes
# the session's config.json.
sms_install() {
    local game_dir="$1" mod_build="$2" mod_project="$3" smoke_build="$4" smoke_project="$5" config="${6:-}"
    local ms="$game_dir/Mods-smoke" problem listing expected
    problem="$(sms_validate_mods_smoke "$game_dir")" || { echo "$problem" >&2; return 1; }
    mkdir -p -- "$ms" || return 1
    printf '%s\n' "$SMS_MODS_SMOKE_CONFIG" >"$ms/SMAPI-config.json" || return 1
    rm -rf -- "$ms/EideeEasyFishing" "$ms/EideeEasyFishing.SmokeTest" || return 1

    mkdir -- "$ms/EideeEasyFishing" || return 1
    cp -- "$mod_build/EideeEasyFishing.dll" "$ms/EideeEasyFishing/" || return 1
    if [[ -f "$mod_build/EideeEasyFishing.pdb" ]]; then
        cp -- "$mod_build/EideeEasyFishing.pdb" "$ms/EideeEasyFishing/" || return 1
    fi
    cp -- "$mod_project/manifest.json" "$ms/EideeEasyFishing/" || return 1
    if [[ -d "$mod_project/i18n" ]]; then
        cp -r -- "$mod_project/i18n" "$ms/EideeEasyFishing/i18n" || return 1
    fi
    if [[ -n "$config" ]]; then
        cp -- "$config" "$ms/EideeEasyFishing/config.json" || return 1
    fi

    mkdir -- "$ms/EideeEasyFishing.SmokeTest" || return 1
    cp -- "$smoke_build/EideeEasyFishing.SmokeTest.dll" "$ms/EideeEasyFishing.SmokeTest/" || return 1
    if [[ -f "$smoke_build/EideeEasyFishing.SmokeTest.pdb" ]]; then
        cp -- "$smoke_build/EideeEasyFishing.SmokeTest.pdb" "$ms/EideeEasyFishing.SmokeTest/" || return 1
    fi
    cp -- "$smoke_project/manifest.json" "$ms/EideeEasyFishing.SmokeTest/" || return 1

    listing="$(find "$ms" -mindepth 1 -maxdepth 1 -printf '%y %f\n' | LC_ALL=C sort)" || return 1
    expected="$(printf '%s\n' "d EideeEasyFishing" "d EideeEasyFishing.SmokeTest" "f SMAPI-config.json" | LC_ALL=C sort)"
    if [[ "$listing" != "$expected" ]]; then
        echo "Mods-smoke after install holds: $(tr '\n' ' ' <<<"$listing")" >&2
        return 1
    fi
}

# Reads the smoke check catalog from the smoke mod's CheckCatalog.cs and prints
# one line per entry: "always <id>" for the check every run selects,
# "group <tag>" for each selectable group tag, and
# "check <id> <explicit:true|false> <tag,tag,...>" for each check. Returns 1
# when the file cannot be read in that form, so the launcher refuses instead
# of validating summaries against a guess.
sms_read_catalog() {
    local file="$1" text name value line ref resolved id explicit tags tag
    local -A consts=()
    text="$(tr -d '\r' <"$file")" || return 1
    while IFS= read -r line; do
        [[ "$line" =~ const\ string\ ([A-Za-z0-9_]+)\ =\ \"([^\"]*)\" ]] || continue
        consts[${BASH_REMATCH[1]}]="${BASH_REMATCH[2]}"
    done <<<"$text"

    resolve() {
        ref="${1//[[:space:]]/}"
        if [[ "$ref" =~ ^\"([^\"]*)\"$ ]]; then
            resolved="${BASH_REMATCH[1]}"
        elif [[ -n "${consts[$ref]:-}" ]]; then
            resolved="${consts[$ref]}"
        else
            return 1
        fi
    }

    local always groups entries count=0
    always="$(grep -oE 'new HashSet<string> *\{ *[A-Za-z0-9_"]+ *\}' <<<"$text" | head -n 1 | sed -E 's/.*\{ *([^ }]+) *\}/\1/')"
    resolve "$always" || { unset -f resolve; return 1; }
    printf 'always %s\n' "$resolved"

    groups="$(grep -oE 'GroupTags *= *\{[^}]*\}' <<<"$text" | head -n 1 | sed -E 's/.*\{([^}]*)\}/\1/')"
    [[ -n "$groups" ]] || { unset -f resolve; return 1; }
    IFS=',' read -r -a refs <<<"$groups"
    for ref in "${refs[@]}"; do
        resolve "$ref" || { unset -f resolve; return 1; }
        printf 'group %s\n' "$resolved"
    done

    entries="$(grep -oE 'new SmokeCheck\( *[A-Za-z0-9_"]+ *, *new\[\] *\{[^}]*\} *, *(true|false)' <<<"$text")"
    while IFS= read -r line; do
        [[ -n "$line" ]] || continue
        [[ "$line" =~ new\ SmokeCheck\(\ *([A-Za-z0-9_\"]+)\ *,\ *new\[\]\ *\{([^}]*)\}\ *,\ *(true|false) ]] || { unset -f resolve; return 1; }
        tags="${BASH_REMATCH[2]}"
        explicit="${BASH_REMATCH[3]}"
        resolve "${BASH_REMATCH[1]}" || { unset -f resolve; return 1; }
        id="$resolved"
        local -a tag_values=()
        IFS=',' read -r -a refs <<<"$tags"
        for tag in "${refs[@]}"; do
            [[ -n "${tag//[[:space:]]/}" ]] || continue
            resolve "$tag" || { unset -f resolve; return 1; }
            tag_values+=("$resolved")
        done
        printf 'check %s %s %s\n' "$id" "$explicit" "$(IFS=,; echo "${tag_values[*]}")"
        count=$((count + 1))
    done <<<"$entries"
    unset -f resolve
    (( count > 0 ))
}

# Prints the selected ids in catalog order, matching CheckCatalog.Select.
# Reads sms_read_catalog output from <catalog_file>. Selects the always-run
# check, explicit ids and checks without an explicit-only flag in each group.
# Unknown tokens go to stdout as "refused <token>". Returns 1 if split-screen
# and single-player checks were selected together.
sms_expected_checks() {
    local catalog_file="$1" tokens="$2" token kind a b c found
    local -A selected=()
    local -a order=() refused=()
    local -a ids=() explicit=() tags=() groups=()
    while read -r kind a b c; do
        case "$kind" in
            always) selected[$a]=1 ;;
            group) groups+=("$a") ;;
            check) ids+=("$a"); explicit+=("$b"); tags+=(",${c:-},") ;;
        esac
    done <"$catalog_file"
    IFS=',' read -r -a order <<<"$tokens"
    for token in "${order[@]}"; do
        [[ -n "$token" ]] || continue
        found=0
        for a in "${!ids[@]}"; do
            if [[ "${ids[$a]}" == "$token" ]]; then
                selected[$token]=1
                found=1
            fi
        done
        (( found == 1 )) && continue
        for b in "${groups[@]}"; do
            [[ "$b" == "$token" ]] && found=1
        done
        if (( found == 1 )); then
            for a in "${!ids[@]}"; do
                if [[ "${tags[$a]}" == *",$token,"* && "${explicit[$a]}" == "false" ]]; then
                    selected[${ids[$a]}]=1
                fi
            done
        else
            refused+=("$token")
        fi
    done
    # Joining a second screen changes the world for the rest of the launch.
    # Check the resolved ids so selecting a group and naming a check agree.
    if [[ -n "${selected[split_screen_join]:-}" || -n "${selected[split_screen_fishing]:-}" ]]; then
        for a in "${!selected[@]}"; do
            case "$a" in
                harness_guards_active | harness_language_applied | split_screen_join | split_screen_fishing) ;;
                *)
                    echo "run $a in a separate --session from the split-screen checks" >&2
                    return 1
                    ;;
            esac
        done
    fi
    for a in "${ids[@]}"; do
        [[ -n "${selected[$a]:-}" ]] && printf 'check %s\n' "$a"
    done
    for a in "${refused[@]}"; do printf 'refused %s\n' "$a"; done
}

# Prints the check results of a summary.json and returns the run's exit code.
# <expected_file> holds sms_expected_checks output for the session.
#   0  complete, valid, no FAIL and no refused id
#   1  a FAIL or refused id, or the smoke's guard verification failed (the
#      smoke ends the run early by design; reason "harness_guards: ...")
#   3  missing, unreadable, for another run, incomplete (complete is not the
#      boolean true), a status other than PASS/FAIL/SKIP, or a selected check
#      or refused token missing from the summary
sms_evaluate_summary() {
    local summary="$1" run_id="$2" expected_file="$3" rid reason fails refused kind id missing=()
    if [[ ! -f "$summary" ]]; then
        echo "summary.json is missing"
        return 3
    fi
    if ! jq -e 'type == "object" and ((.checks // []) | type == "array") and ((.refused // []) | type == "array")' "$summary" >/dev/null 2>&1; then
        echo "summary.json is not valid"
        return 3
    fi
    rid="$(jq -r '.runId // ""' "$summary")"
    if [[ "$rid" != "$run_id" ]]; then
        echo "summary.json is for run '$rid', not $run_id"
        return 3
    fi
    jq -r '(.checks // [])[] | "\(.status) \(.id): \(.message // "")"' "$summary"
    jq -r '(.refused // [])[] | "REFUSED \(.): unknown check id"' "$summary"
    reason="$(jq -r '.reason // "" | tostring' "$summary")"
    if ! jq -e '.complete == true' "$summary" >/dev/null; then
        if [[ "$reason" == harness_guards:* ]]; then
            echo "the smoke's guard verification failed; the run was aborted"
            return 1
        fi
        echo "summary.json is incomplete: ${reason:-complete is not true}"
        return 3
    fi
    if ! jq -e '(.checks // []) | length > 0 and all(.[]; (.status | IN("PASS", "FAIL", "SKIP")) and (.id | type == "string"))' "$summary" >/dev/null; then
        echo "summary.json has no checks, or a check without an id or with a status other than PASS, FAIL or SKIP"
        return 3
    fi
    while read -r kind id; do
        [[ -n "$kind" ]] || continue
        if [[ "$kind" == "check" ]]; then
            jq -e --arg id "$id" 'any((.checks // [])[]; .id == $id) or any((.refused // [])[]; . == $id)' "$summary" >/dev/null || missing+=("$id")
        else
            jq -e --arg id "$id" 'any((.refused // [])[]; . == $id)' "$summary" >/dev/null || missing+=("refused:$id")
        fi
    done <"$expected_file"
    if (( ${#missing[@]} > 0 )); then
        echo "summary.json lacks selected checks: ${missing[*]}"
        return 3
    fi
    fails="$(jq '[(.checks // [])[] | select(.status == "FAIL")] | length' "$summary")"
    refused="$(jq '(.refused // []) | length' "$summary")"
    if (( fails > 0 || refused > 0 )); then
        return 1
    fi
    return 0
}

# Checks that <profile> is an expected-outcome profile:
# {"description": "...", "expected": {"<check-id>": "PASS"|"FAIL"|"SKIP", ...}}.
sms_validate_profile() {
    jq -e 'type == "object" and (.description | type == "string")
        and (.expected | type == "object") and (.expected | length > 0)
        and all(.expected[]; . == "PASS" or . == "FAIL" or . == "SKIP")' "$1" >/dev/null 2>&1
}

# Compares every check of <summary> and every selected check (sms_expected_checks
# output in <expected_file>) with <profile>. Prints one line per check
# ("as expected" or "MISMATCH (expected X, got Y)"; a check missing from the
# profile or from the summary is a mismatch), then a totals line. <launcher_checks>
# (optional) holds "<id> <STATUS>" lines of checks the launcher runs itself,
# such as i18n_keys_complete; each is compared only when the profile lists it.
# Returns 0 when every check matches the profile, 1 otherwise.
sms_compare_profile() {
    local summary="$1" profile="$2" expected_file="$3" launcher_checks="${4:-}" id got want mismatches=0 matched=0 expected_fails=0
    local lang="${5:-}" entries kind
    local -A seen=() actual=() expected=()
    local -a ids=()
    # Read each JSON file once, even for sessions with many checks.
    entries="$(jq -r '(.checks // [])[] | [.id, .status] | @tsv' "$summary")" || return 1
    while IFS=$'\t' read -r id got; do
        [[ -n "$id" && -z "${seen[$id]:-}" ]] || continue
        seen[$id]=1
        actual[$id]="$got"
        ids+=("$id")
    done <<<"$entries"
    while read -r kind id; do
        [[ "$kind" == check && -n "$id" && -z "${seen[$id]:-}" ]] || continue
        seen[$id]=1
        ids+=("$id")
    done <"$expected_file"
    entries="$(jq -r '.expected | to_entries[] | [.key, .value] | @tsv' "$profile")" || return 1
    while IFS=$'\t' read -r id want; do
        [[ -n "$id" ]] && expected[$id]="$want"
    done <<<"$entries"
    if [[ -n "$lang" && "${expected[harness_language_applied]:-}" == SKIP ]]; then
        expected[harness_language_applied]=PASS
    fi
    for id in "${ids[@]}"; do
        got="${actual[$id]:-missing}"
        want="${expected[$id]:-unlisted}"
        if [[ "$want" == "unlisted" ]]; then
            echo "MISMATCH $id: not in the profile (got $got)"
            mismatches=$((mismatches + 1))
        elif [[ "$got" == "$want" ]]; then
            echo "as expected $id: $got"
            matched=$((matched + 1))
            [[ "$got" == "FAIL" ]] && expected_fails=$((expected_fails + 1))
        else
            echo "MISMATCH $id: expected $want, got $got"
            mismatches=$((mismatches + 1))
        fi
    done
    if [[ -n "$launcher_checks" && -f "$launcher_checks" ]]; then
        while read -r id got; do
            [[ -n "$id" ]] || continue
            want="${expected[$id]:-unlisted}"
            [[ "$want" == "unlisted" ]] && continue
            if [[ "$got" == "$want" ]]; then
                echo "as expected $id: $got"
                matched=$((matched + 1))
                [[ "$got" == "FAIL" ]] && expected_fails=$((expected_fails + 1))
            else
                echo "MISMATCH $id: expected $want, got $got"
                mismatches=$((mismatches + 1))
            fi
        done <"$launcher_checks"
    fi
    if (( mismatches == 0 )); then
        echo "profile: matches profile ($matched checks as expected, $expected_fails of them expected FAILs)"
        return 0
    fi
    echo "profile: $mismatches MISMATCH(es), $matched as expected ($expected_fails expected FAILs)"
    return 1
}

# Keeps the session directories of the newest <keep> invocations in <runs_dir>
# and deletes the other run directories. Only names in the launcher's run id
# format count (<invocation id>-s<N>, the invocation id being
# YYYYMMDD-HHMMSS-<8 hex>, so name order is time order); every session of a
# kept invocation stays. Directories named after the remaining arguments are
# never deleted, nor is anything else in <runs_dir> (.lock, .active, other
# names). Nothing outside <runs_dir> is touched.
sms_prune_runs() {
    local runs_dir="$1" keep="$2"
    shift 2
    local -A protected=() kept=()
    local name names invocation count=0 failed=0
    for name in "$@"; do protected[$name]=1; done
    names="$(find "$runs_dir" -mindepth 1 -maxdepth 1 -type d -regextype posix-extended \
        -regex '.*/[0-9]{8}-[0-9]{6}-[0-9a-f]{8}-s[0-9]+' -printf '%f\n')" || return 1
    [[ -n "$names" ]] || return 0
    while IFS= read -r invocation; do
        count=$((count + 1))
        (( count <= keep )) && kept[$invocation]=1
    done < <(sed -E 's/-s[0-9]+$//' <<<"$names" | LC_ALL=C sort -u -r)
    while IFS= read -r name; do
        [[ -n "${kept[${name%-s*}]:-}" ]] && continue
        [[ -n "${protected[$name]:-}" ]] && continue
        rm -rf -- "${runs_dir:?}/$name" || failed=1
    done <<<"$names"
    (( failed == 0 ))
}
