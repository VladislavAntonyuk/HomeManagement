#!/usr/bin/env bash
# Saves the data of the hub, its devices and containers as one archive on the USB disk. See Backup in ReadMe.md.
# install.sh copies it to a folder of root, and a systemd timer runs it every night; restore.sh reads the archives.
# Usage: backup.sh                    make a backup and delete the ones that are no longer needed
#        backup.sh --notify-failure   tell the phone that the last run failed; the systemd unit runs it by OnFailure
set -euo pipefail

. "$(dirname "$(readlink -f "$0")")/backup-common.sh"

keep_daily=7
keep_weekly=4
keep_monthly=6
# Left free on the disk, which Frigate records to as well.
reserve_mb="${BACKUP_RESERVE_MB:-1024}"
# A missed run starts right after the board does, when the USB disk may not be mounted yet.
disk_wait_seconds="${BACKUP_DISK_WAIT:-300}"

tools=(python3 -B "$library/backup-archive.py")

# The text goes through standard input and the token stays in the settings file, so neither is in the process list.
notify() {
    "${tools[@]}" notify "$projects/HomeManagement/appsettings.json" "$1"
}

if [ "${1:-}" = --notify-failure ]; then
    # The last lines the script wrote say why, also when it was killed.
    reason="$(journalctl --identifier=home-management-backup --lines=3 --output=cat --no-pager 2> /dev/null || true)"
    notify "Hub backup failed" <<< "${reason:-No details in the log.}"
    exit 0
fi
[ $# -eq 0 ] || fail "Unknown option $1."

umask 077
take_lock

waited=0
until (require_disk) 2> /dev/null || [ "$waited" -ge "$disk_wait_seconds" ]; do
    [ "$waited" -gt 0 ] || echo "Waiting for the backup disk at $disk."
    sleep 5
    waited=$((waited + 5))
done
require_disk writable

mkdir -p "$folder"
work="$folder/.work"
archive="$folder/home-management-$(date +%Y%m%d-%H%M%S).tar.gz"
partial="$archive.partial"
trap 'rm -rf "$work" "$partial"' EXIT

# Leftovers of a run that lost power or was killed. The lock is held, so nobody is writing them.
rm -rf "$work"
for path in "$folder"/home-management-*.tar.gz.partial; do
    name="${path##*/}"
    if [[ "${name%.partial}" =~ $archive_pattern ]]; then
        rm -f "$path" "${path%.partial}.sha256"
    fi
done
mkdir "$work"

# What to save, as pairs: the name in the archive and the path.
entries=()
manifest="$work/MANIFEST"
echo "created $(date --iso-8601=seconds) on $(uname -n)" > "$manifest"
add() {
    # Docker creates an empty folder when the data of a container is gone.
    if [ -e "$2" ] && { [ ! -d "$2" ] || [ -n "$(ls -A "$2")" ]; }; then
        entries+=("$1" "$2")
        echo "saved $1" >> "$manifest"
    else
        echo "Missing or empty, left out: $2"
        echo "missing $1" >> "$manifest"
    fi
}
for part in "${parts[@]}"; do
    path="$(part_path "$part")"
    case "$part" in
        compose)
            add compose/docker-compose.yml "$path/docker-compose.yml"
            add compose/ntfy.env "$path/ntfy.env"
            ;;
        settings)
            add settings/HomeManagement/appsettings.json "$path/HomeManagement/appsettings.json"
            for file in "$path"/HomeManagement*/appsettings*.json; do
                name="${file#"$path"/}"
                # A folder ending with .new is a deploy in progress.
                if [ -f "$file" ] && [[ "$name" != *.new/* ]] && [ "$name" != HomeManagement/appsettings.json ]; then
                    add "settings/$name" "$file"
                fi
            done
            ;;
        *) add "$part" "$path" ;;
    esac
done

echo "Writing $archive"
# Also reads the finished file back from the disk and compares it with what was written.
checksum="$("${tools[@]}" create "$partial" "$work" "$((reserve_mb * 1024 * 1024))" "${entries[@]}")"

# Something that was saved last time and is gone now would otherwise only be noticed when it is needed.
gone=
previous="$(list_archives | sed -n 1p)"
if [ -n "$previous" ]; then
    # Not with sort and comm: they can disagree about the order, which depends on the locale, and then comm fails.
    gone="$(read_manifest "$folder/$previous" |
        awk 'NR == FNR { now[$0]; next } /^saved / && !($0 in now) { print substr($0, 7) }' "$manifest" - | xargs)"
fi

# The archive gets its name last: a file with the final name is always complete and has its checksum.
echo "$checksum *${archive##*/}" > "$work/checksum"
mv "$work/checksum" "$archive.sha256"
mv "$partial" "$archive"
sync -f "$archive"
echo "Saved $(du -h "$archive" | cut -f 1)."

# Keeps the newest backup of each of the last days, weeks and months that have one, so a long pause deletes nothing.
# The last backup that has something newer ones do not have is kept as well, e.g. keys that were lost since.
declare -A days=() weeks=() months=() seen=()
while read -r name; do
    day="${name:16:8}"
    week="$(date -d "$day" +%G-%V)"
    month="${day:0:6}"
    keep=
    if [ -z "${days[$day]:-}" ] && [ "${#days[@]}" -lt "$keep_daily" ]; then days[$day]=1 keep=1; fi
    if [ -z "${weeks[$week]:-}" ] && [ "${#weeks[@]}" -lt "$keep_weekly" ]; then weeks[$week]=1 keep=1; fi
    if [ -z "${months[$month]:-}" ] && [ "${#months[@]}" -lt "$keep_monthly" ]; then months[$month]=1 keep=1; fi
    while read -r _ item; do
        if [ -z "${seen[$item]:-}" ]; then seen[$item]=1 keep=1; fi
    done < <(read_manifest "$folder/$name" | grep '^saved ')
    if [ -z "$keep" ] && [ "$name" != "${archive##*/}" ]; then
        rm -f "$folder/$name" "$folder/$name.sha256"
        echo "Deleted the old backup $name."
    fi
done < <(list_archives)

if [ -n "$gone" ]; then
    message="Not found any more: $gone. The last backup that has it is kept: $previous"
    echo "$message"
    notify "Hub backup is incomplete" <<< "$message"
fi
