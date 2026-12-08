#!/usr/bin/env bash
#
# List the translation keys each locale file of a mod lacks compared with
# i18n/default.json.
#
# Usage: scripts/check-i18n.sh <mod-project-dir>
#
# Prints one line per locale file (every i18n/*.json other than default.json):
#   <locale>: complete
#   <locale>: missing <n> keys: key1, key2, ...
#
# Exit status:
#   0  every locale has every default.json key
#   1  a locale lacks at least one key
#   2  the folder, default.json or a locale file is missing, unreadable or not
#      a JSON object
#
set -uo pipefail

if [[ $# -ne 1 ]]; then
    echo "usage: scripts/check-i18n.sh <mod-project-dir>" >&2
    exit 2
fi
i18n="$1/i18n"
default="$i18n/default.json"
if [[ ! -r "$default" ]]; then
    echo "error: cannot read $default" >&2
    exit 2
fi
if ! jq -e 'type == "object"' "$default" >/dev/null 2>&1; then
    echo "error: $default is not a JSON object" >&2
    exit 2
fi

shopt -s nullglob
locales=()
for f in "$i18n"/*.json; do
    [[ "$(basename -- "$f")" == "default.json" ]] || locales+=("$f")
done
shopt -u nullglob

status=0
for f in "${locales[@]}"; do
    locale="$(basename -- "$f" .json)"
    if [[ ! -r "$f" ]] || ! jq -e 'type == "object"' "$f" >/dev/null 2>&1; then
        echo "error: $f is unreadable or not a JSON object" >&2
        exit 2
    fi
    if ! missing="$(jq -r --slurpfile d "$default" '($d[0] | keys) - keys | .[]' "$f" 2>/dev/null)"; then
        echo "error: could not compare $f with $default" >&2
        exit 2
    fi
    if [[ -z "$missing" ]]; then
        echo "$locale: complete"
    else
        echo "$locale: missing $(wc -l <<<"$missing") keys: $(paste -sd, <<<"$missing" | sed 's/,/, /g')"
        status=1
    fi
done
exit "$status"
