# Shared by backup.sh and restore.sh: what is backed up, and where the backups are. Not run on its own.
# Every path can be overridden with an environment variable, e.g. for a test; install.sh writes the hub's values to settings.sh.

library="$(dirname "$(readlink -f "${BASH_SOURCE[0]}")")"
if [ -f "$library/settings.sh" ]; then
    . "$library/settings.sh"
fi

home="${BACKUP_HOME:?is not set}"
disk="${BACKUP_DISK:?is not set}"
certificates="${CERTIFICATE_DIRECTORY:-/etc/home-management}"
units="${SYSTEMD_DIRECTORY:-/etc/systemd/system}"
lock="${BACKUP_LOCK:-/run/home-management-backup.lock}"
projects="$home/Projects"
folder="$disk/home-management-backup"

# Only files with exactly this name are ever listed, restored by name or deleted.
archive_pattern='^home-management-[0-9]{8}-[0-9]{6}\.tar\.gz$'

# A part is what restore.sh can restore on its own. In the archive it is a top folder of the same name.
parts=(hub keys analytics certificates matter mosquitto ntfy frigate compose settings)

# The folder a part is kept in. "compose" and "settings" are single files below it, the others are the whole folder.
part_path() {
    case "$1" in
        hub) echo "$home/.local/share/HomeManagement" ;;
        # ASP.NET Core keeps the keys of the sign-in cookies here by default.
        keys) echo "$home/.aspnet/DataProtection-Keys" ;;
        analytics) echo "$home/.local/share/HomeManagement.Analytics" ;;
        certificates) echo "$certificates" ;;
        matter) echo "$projects/matter-server" ;;
        mosquitto) echo "$projects/mosquitto" ;;
        ntfy) echo "$projects/ntfy" ;;
        frigate) echo "$projects/frigate/config" ;;
        compose | settings) echo "$projects" ;;
        *) return 1 ;;
    esac
}

is_file_part() {
    [ "$1" = compose ] || [ "$1" = settings ]
}

fail() {
    echo "$*" >&2
    exit 1
}

# Without this check a missing disk would mean writing to the board's own storage, into the empty mount folder.
require_disk() {
    local options
    # Opening the folder mounts the disk if it is mounted on demand.
    ls "$disk" > /dev/null 2>&1 || true
    options="$(findmnt --noheadings --output OPTIONS --mountpoint "$disk" | tail -n 1)" || true
    [ -n "$options" ] || fail "The backup disk is not mounted at $disk."
    if [ "${1:-}" = writable ] && [[ ",$options," == *,ro,* ]]; then
        fail "The backup disk at $disk is mounted read-only. It may need a file system check."
    fi
}

# Names of the finished backups, the newest first. An interrupted one has another name.
list_archives() {
    local path name
    for path in "$folder"/home-management-*.tar.gz; do
        name="${path##*/}"
        if [[ "$name" =~ $archive_pattern ]] && [ -f "$path" ] && [ ! -L "$path" ]; then
            echo "$name"
        fi
    done | sort -r
}

# The first file of an archive, so reading it does not unpack the rest. A line is "saved <name>" or "missing <name>".
read_manifest() {
    tar -xzOf "$1" --occurrence=1 MANIFEST
}

# A backup and a restore never run at the same time. The lock ends with the process, also when it is killed.
take_lock() {
    exec 9> "$lock"
    flock --nonblock 9 || fail "Another backup or restore is running."
}
