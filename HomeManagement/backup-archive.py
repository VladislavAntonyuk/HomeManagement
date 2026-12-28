"""The parts of backup.sh that a shell cannot do safely. Needs only the standard library of Python.

create <output> <work folder> <bytes to leave free> (<name in the archive> <path>)...
    Writes the tar.gz archive, verifies it and prints its SHA-256.
    Live SQLite databases are saved with SQLite's online backup, never as a plain copy.
notify <appsettings.json of the hub> <title>
    Publishes the text from standard input to the ntfy topic of the hub.
"""
import contextlib
import gzip
import hashlib
import json
import os
import re
import shutil
import sqlite3
import sys
import tarfile
import tempfile
import time
import urllib.error
import urllib.request
from pathlib import Path

# The backup is worthless without it.
REQUIRED_DATABASE = "hub/home_management.db"

# Folders saved empty: they fill up again on their own.
EMPTY_FOLDERS = {"mosquitto/log", "frigate/model_cache"}

# Language models can be downloaded again.
SKIPPED_SUFFIXES = (".rkllm", ".gguf")

# Part of the database next to them; the snapshot of the database already has their content.
SQLITE_COMPANIONS = ("-wal", "-shm", "-journal")

BLOCK = 1024 * 1024


def log(text):
    print(text, file=sys.stderr, flush=True)


def is_database(path):
    try:
        with open(path, "rb") as file:
            return file.read(16) == b"SQLite format 3\0"
    except FileNotFoundError:
        return False  # Deleted just now.


def size_of(path):
    try:
        return path.stat().st_size
    except FileNotFoundError:
        return 0


def find_items(name, path):
    """Yields the name in the archive, the path and whether it is a database, a folder before its content."""
    if path.is_symlink() or not path.is_dir():
        yield name, path, path.is_file() and not path.is_symlink() and is_database(path)
        return

    yield name, path, False
    if name in EMPTY_FOLDERS:
        return
    children = sorted(path.iterdir())
    databases = {child.name for child in children if child.is_file() and is_database(child)}
    companions = {database + suffix for database in databases for suffix in SQLITE_COMPANIONS}
    for child in children:
        if child.name not in companions and not child.name.endswith(SKIPPED_SUFFIXES):
            yield from find_items(f"{name}/{child.name}", child)


def snapshot(source, target):
    """Copies a database that is in use, including what is still in its write-ahead log, and checks the copy."""
    try:
        with contextlib.closing(sqlite3.connect(f"{source.as_uri()}?mode=ro", uri=True, timeout=60)) as live, \
                contextlib.closing(sqlite3.connect(target)) as copy:
            # All pages in one step: a writer cannot make it start again, and in WAL mode it does not block one either.
            live.backup(copy)
        # immutable: nothing else uses the copy, so no lock or log files are needed on the USB disk.
        with contextlib.closing(sqlite3.connect(f"{target.as_uri()}?immutable=1", uri=True)) as copy:
            result = copy.execute("PRAGMA integrity_check(1)").fetchone()[0]
    except sqlite3.Error as error:
        sys.exit(f"The database {source} cannot be saved: {error}.")
    if result != "ok":
        sys.exit(f"The database {source} is damaged: {' '.join(result.split())}.")


def copy_stable(source, target):
    """Copies a file; one that changes meanwhile is copied again."""
    for _ in range(5):
        before = os.stat(source)
        target.seek(0)
        target.truncate()
        with open(source, "rb") as file:
            shutil.copyfileobj(file, target, BLOCK)
        after = os.stat(source)
        if (before.st_ino, before.st_size, before.st_mtime_ns) == (after.st_ino, after.st_size, after.st_mtime_ns) \
                and target.tell() == after.st_size:
            return
        time.sleep(1)
    log(f"Kept changing while it was read: {source}")


class HashingWriter:
    def __init__(self, file):
        self.file = file
        self.hash = hashlib.sha256()

    def write(self, data):
        self.hash.update(data)
        return self.file.write(data)

    def flush(self):
        self.file.flush()


def create(output, work, reserve, entries):
    items = [item for name, path in entries for item in find_items(name, Path(path).resolve())]
    if not any(name == REQUIRED_DATABASE and database for name, _, database in items):
        sys.exit("The hub database home_management.db is missing or is not a database.")

    # The archive could be as large as the files, and one database at a time is also copied next to it.
    sizes = [size_of(path) + (size_of(Path(f"{path}-wal")) if database else 0) for _, path, database in items]
    needed = sum(sizes) + max(sizes) + reserve
    free = shutil.disk_usage(work).free
    if free < needed:
        sys.exit(f"Not enough space on the backup disk: {free // BLOCK} MB free, {needed // BLOCK} MB needed.")

    count = 0
    with open(output, "wb") as file:
        writer = HashingWriter(file)
        with gzip.GzipFile(filename="", fileobj=writer, mode="wb", compresslevel=6) as compressed, \
                tarfile.open(fileobj=compressed, mode="w|", format=tarfile.PAX_FORMAT) as archive:
            for name, path, database in [("MANIFEST", work / "MANIFEST", False), *items]:
                try:
                    # The owner, mode and time are those of the original, also for a database saved from its copy.
                    info = archive.gettarinfo(path, name)
                    if info is None:
                        continue  # A socket.
                    if info.islnk():
                        info.type, info.linkname = tarfile.REGTYPE, ""
                    if not info.isreg():
                        archive.addfile(info)
                    elif database:
                        copy = work / "database"
                        snapshot(path, copy)
                        info.size = copy.stat().st_size
                        with open(copy, "rb") as content:
                            archive.addfile(info, content)
                        copy.unlink()
                    else:
                        with tempfile.SpooledTemporaryFile(16 * BLOCK, dir=work) as content:
                            copy_stable(path, content)
                            info.size = content.tell()
                            content.seek(0)
                            archive.addfile(info, content)
                except FileNotFoundError:
                    if database:
                        raise
                    log(f"Deleted while the backup was running, left out: {path}")
                    continue
                count += 1
        file.flush()
        os.fsync(file.fileno())
        # Makes the check below read the disk, not the memory.
        if hasattr(os, "posix_fadvise"):
            os.posix_fadvise(file.fileno(), 0, 0, os.POSIX_FADV_DONTNEED)

    checksum = writer.hash.hexdigest()
    verify(output, checksum, count)
    return checksum


def verify(path, checksum, count):
    actual = hashlib.sha256()
    with open(path, "rb") as file:
        while block := file.read(BLOCK):
            actual.update(block)
    if actual.hexdigest() != checksum:
        sys.exit("The archive on the disk differs from what was written. The disk may be failing.")
    with tarfile.open(path, "r|gz") as archive:
        found = sum(1 for _ in archive)
    if found != count:
        sys.exit(f"The archive has {found} entries instead of {count}.")


def read_settings(path):
    """Reads JSON as .NET does: with comments, trailing commas and names in any case."""
    text = Path(path).read_text(encoding="utf-8-sig")
    string = r'"(?:\\.|[^"\\])*"'
    text = re.sub(rf"({string})|//[^\n]*|/\*.*?\*/", lambda match: match[1] or " ", text, flags=re.DOTALL)
    text = re.sub(rf"({string})|,(?=\s*[}}\]])", lambda match: match[1] or "", text)
    return json.loads(text, object_pairs_hook=lambda pairs: {name.lower(): value for name, value in pairs})


def notify(settings_path, title, message):
    settings = read_settings(settings_path).get("ntfy")
    if not settings:
        sys.exit("The hub has no Ntfy settings, so no notification was sent.")

    # The same request as NtfyNotificationSender of the hub.
    body = {"topic": settings["topic"], "title": title, "message": message}
    request = urllib.request.Request(settings["serverurl"], json.dumps(body).encode(), {"Content-Type": "application/json"})
    if token := settings.get("accesstoken"):
        request.add_unredirected_header("Authorization", f"Bearer {token}")

    for attempt in range(3):
        if attempt > 0:
            time.sleep(10)
        try:
            urllib.request.urlopen(request, timeout=30).close()
            return
        except urllib.error.HTTPError as error:
            problem = f"HTTP {error.code}"
        except OSError as error:
            problem = str(error)
        except Exception as error:
            # Its text could quote the token.
            sys.exit(f"The notification was not sent: {type(error).__name__}.")
    sys.exit(f"The notification was not sent: {problem}.")


def main():
    command, *arguments = sys.argv[1:]
    if command == "create":
        output, work, reserve, *entries = arguments
        print(create(output, Path(work).absolute(), int(reserve), list(zip(entries[::2], entries[1::2]))))
    elif command == "notify":
        settings_path, title = arguments
        notify(settings_path, title, sys.stdin.read().strip())
    else:
        sys.exit(f"Unknown command {command}.")


if __name__ == "__main__":
    main()
