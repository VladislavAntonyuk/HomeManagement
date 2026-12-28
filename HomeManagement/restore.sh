#!/usr/bin/env bash
# Restores data of the hub from an archive that backup.sh made. See Backup in ReadMe.md.
# Usage: restore.sh                                     list the backups
#        restore.sh <archive> [part...]                 check the archive and show what would be restored, all parts by default
#        restore.sh <archive> [part...] --apply         restore it
# <archive> is "latest", a name from the list, or the path of an archive anywhere else.
# The replaced data is kept next to the restored data, with .before-restore-<time> added to its name.
set -euo pipefail

. "$(dirname "$(readlink -f "$0")")/backup-common.sh"

apply=
arguments=()
for argument in "$@"; do
    case "$argument" in
        --apply) apply=1 ;;
        -*) fail "Unknown option $argument." ;;
        *) arguments+=("$argument") ;;
    esac
done

if [ "${#arguments[@]}" -eq 0 ]; then
    require_disk
    echo "Backups in $folder:"
    list_archives | while read -r name; do
        echo "  $name  $(du -h "$folder/$name" | cut -f 1)"
    done
    echo "Parts: ${parts[*]}"
    echo "Show what a restore would do: $0 latest [part...]"
    exit 0
fi

archive="${arguments[0]}"
wanted=("${arguments[@]:1}")
if [[ "$archive" != */* ]]; then
    require_disk
    if [ "$archive" = latest ]; then
        archive="$(list_archives | sed -n 1p)"
        [ -n "$archive" ] || fail "There are no backups in $folder."
    fi
    archive="$folder/$archive"
fi
[ -f "$archive" ] || fail "$archive does not exist."
archive="$(readlink -f "$archive")"

work="$(mktemp -d)"
stagings=()
trap 'rm -rf "$work" "${stagings[@]}"' EXIT

echo "Checking $archive"
if [ -f "$archive.sha256" ]; then
    [ "$(cut -d ' ' -f 1 "$archive.sha256")" = "$(sha256sum < "$archive" | cut -d ' ' -f 1)" ] ||
        fail "The archive is damaged: its checksum does not match. Choose another one."
else
    echo "It has no .sha256 file next to it, so only its own checksum is checked."
fi
gzip --test < "$archive" || fail "The archive is damaged. Choose another one."
tar -tzf "$archive" > "$work/files" || fail "The archive is damaged. Choose another one."
echo "Backup $(read_manifest "$archive" | sed -n 1p)."

in_archive() {
    grep -q "^$1/" "$work/files"
}

if [ "${#wanted[@]}" -eq 0 ]; then
    for part in "${parts[@]}"; do
        if in_archive "$part"; then
            wanted+=("$part")
        else
            echo "Not in this backup: $part"
        fi
    done
fi

# What is replaced, as "<part> <path in the archive> <target>", and what uses it.
replacements=()
services=()
containers=()
add_unique() {
    local -n list="$1"
    [[ " ${list[*]} " == *" $2 "* ]] || list+=("$2")
}
for part in "${wanted[@]}"; do
    path="$(part_path "$part")" || fail "Unknown part $part. Parts: ${parts[*]}"
    in_archive "$part" || fail "$part is not in this backup."

    if is_file_part "$part"; then
        while read -r file; do
            replacements+=("$part|$file|$path/${file#"$part"/}")
        done < <(grep "^$part/.*[^/]$" "$work/files")
    else
        replacements+=("$part|$part|$path")
    fi

    case "$part" in
        hub | keys | certificates) add_unique services home-management ;;
        analytics) add_unique services home-management-analytics ;;
        matter) add_unique containers matter-server ;;
        mosquitto | ntfy | frigate) add_unique containers "$part" ;;
        # ntfy is the only container that reads ntfy.env.
        compose) add_unique containers ntfy ;;
        settings)
            while IFS=/ read -r _ project _; do
                for unit in $(grep -lsxF "WorkingDirectory=$projects/$project/" "$units"/*.service || true); do
                    add_unique services "$(basename "$unit" .service)"
                done
            done < <(grep "^settings/.*[^/]$" "$work/files")
            ;;
    esac
done

echo "To restore:"
for replacement in "${replacements[@]}"; do
    IFS='|' read -r _ source target <<< "$replacement"
    if [ -e "$target" ]; then
        echo "  $source -> $target (the current one is kept)"
    else
        echo "  $source -> $target (does not exist now)"
    fi
done
echo "Stopped meanwhile, if they are running: ${services[*]} ${containers[*]}"

if [ -z "$apply" ]; then
    echo "Nothing was changed. Add --apply to restore."
    exit 0
fi

[ "$(id -u)" -eq 0 ] || fail "Run it with sudo."
# The terminal of the Home page belongs to the hub's service: stopping the hub would end this script halfway.
if grep -qs 'home-management\.service' "${RESTORE_CGROUP:-/proc/self/cgroup}"; then
    fail "This terminal is part of the hub, which the restore stops. Run it over SSH instead."
fi
take_lock

# Folders that a new system does not have yet must belong to the user, not to root.
make_parent() {
    [ -d "$1" ] && return
    make_parent "$(dirname "$1")"
    mkdir "$1"
    if [[ "$1" == "$home"/* ]]; then
        chown --reference="$home" "$1"
    fi
}

# Everything is unpacked first, next to its target, so the services stop only for a few renames.
declare -A staging_of=()
for part in "${wanted[@]}"; do
    parent="$(dirname "$(part_path "$part")")"
    if is_file_part "$part"; then
        parent="$projects"
    fi
    make_parent "$parent"
    size="$(tar -tvzf "$archive" "$part" | awk '{ sum += $3 } END { printf "%d", sum / 1024 }')"
    free="$(df --output=avail -k "$parent" | tail -n 1)"
    # 256 MB stay free for the services that are still running.
    [ "$((size + 262144))" -lt "$free" ] || fail "Not enough space in $parent to restore $part. Nothing was changed."
    staging="$(mktemp -d "$parent/.home-management-restore.XXXXXX")"
    stagings+=("$staging")
    staging_of[$part]="$staging"
    echo "Unpacking $part"
    # As root, tar restores owners, by name where this system has the user, and modes.
    tar -xzpf "$archive" -C "$staging" "$part"
done

suffix="before-restore-$(date +%Y%m%d-%H%M%S)"
started=

start_all() {
    started=1
    local failed=0 name compose_services=()
    # A restored compose file starts everything in it, a single part only its own container.
    if [[ " ${wanted[*]} " != *" compose "* ]]; then
        # The mosquitto container is the service "mqtt"; the others have the same name.
        compose_services=("${containers[@]/#mosquitto/mqtt}")
    fi
    if [ "${#containers[@]}" -gt 0 ]; then
        if command -v docker > /dev/null && [ -f "$projects/docker-compose.yml" ]; then
            # Creates the containers on a new system, and again when ntfy.env changed.
            docker compose -f "$projects/docker-compose.yml" up --detach "${compose_services[@]}" || failed=1
        else
            echo "Docker or $projects/docker-compose.yml is missing, so no containers were started."
        fi
    fi
    # The restored certificate may not cover the addresses this machine has now.
    if [[ " ${wanted[*]} " == *" certificates "* ]] && [ -f "$units/home-management-certificates.service" ]; then
        systemctl start home-management-certificates || failed=1
    fi
    for name in "${services[@]}"; do
        if systemctl is-enabled --quiet "$name" 2> /dev/null; then
            systemctl start "$name" || failed=1
        else
            echo "$name is not installed or not enabled, so it was not started."
        fi
    done
    return "$failed"
}

# An error or Ctrl+C after the services stopped puts the replaced data back and starts them again.
finish() {
    local replacement part source target staged
    if [ -z "$started" ]; then
        echo "The restore did not finish. Putting the previous data back." >&2
        for replacement in "${replacements[@]}"; do
            IFS='|' read -r part source target <<< "$replacement"
            staged="${staging_of[$part]}/$source"
            # Only what was moved out of the staging folder is moved back into it; nothing is deleted at the target.
            if [ ! -e "$staged" ] && [ -e "$target" ]; then
                mv -T "$target" "$staged"
            fi
            if [ ! -e "$target" ] && [ -e "$target.$suffix" ]; then
                mv -T "$target.$suffix" "$target"
            fi
        done
        start_all || true
    fi
    rm -rf "$work" "${stagings[@]}"
}
trap finish EXIT

for service in "${services[@]}"; do
    if [ -f "$units/$service.service" ]; then
        echo "Stopping $service"
        systemctl stop "$service"
    fi
done
for container in "${containers[@]}"; do
    if command -v docker > /dev/null && docker container inspect "$container" > /dev/null 2>&1; then
        echo "Stopping $container"
        docker stop "$container" > /dev/null
    fi
done

for replacement in "${replacements[@]}"; do
    IFS='|' read -r part source target <<< "$replacement"
    make_parent "$(dirname "$target")"
    if [ -e "$target" ]; then
        mv -T "$target" "$target.$suffix"
    fi
    mv -T "${staging_of[$part]}/$source" "$target"
    echo "Restored $target"
done

start_all || fail "The data is restored, but not everything started, see above."
echo "Done. The replaced data has names ending with .$suffix; delete it once everything works."
