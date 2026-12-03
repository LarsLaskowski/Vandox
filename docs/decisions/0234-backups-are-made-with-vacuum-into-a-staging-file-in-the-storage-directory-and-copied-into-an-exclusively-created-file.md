# 0234: Backups are made with VACUUM INTO a staging file in the storage directory and copied into an exclusively created file

- **Status:** Accepted
- **Date:** 2026-12-01
- **Area:** Database maintenance
- **Source:** Issue #55
- **Supersedes:** —

## Context

Issue #55 asks for a scheduled online backup of `vandox.db` while ingest, the web UI and retention keep working, to a host folder
(a NAS shared folder bind-mounted at `/backups`), with rotation and an integrity check. The database runs in WAL mode with one writer
and query-only readers ([Storage](../areas/storage.md)). The container has a read-only root and `/tmp` as a `tmpfs` in its 512 MiB
memory limit. The backup folder is writable by others with access to the share, so no path SQLite opens may lie in it. Probes with
SQLite 3.53 (the bundled e_sqlite3 is 3.53.4) showed that `VACUUM INTO` refuses to run on a `query_only` connection, reads one
snapshot while another connection commits, and opens its target by name: a link at the target name is followed; given
`/proc/self/fd/<n>`, SQLite resolves it with `readlink` and opens the resulting name (`O_CREAT|O_NOFOLLOW`, mode `0644`), so after the
name was unlinked it creates `<name> (deleted)` — through a link planted there, anywhere the container's user can write — and it
creates `<name>-journal` by name, which a planted link turns into a failure.

## Options considered

1. **SQLite's online backup API (`SqliteConnection.BackupDatabase`).** Copies pages as they are, free pages included, so a backup is
   as large as the file; the destination is a SQLite connection opened by name in the backup folder. Rejected.
2. **Copy `vandox.db` and its `-wal` as files after a checkpoint.** Needs the writer held for the whole copy to be consistent, which
   pauses ingest. Rejected.
3. **`VACUUM INTO` the target path in the backup folder.** Follows a link at the target name. Rejected.
4. **`VACUUM INTO` the `/proc/self/fd/<n>` path of an exclusively created temporary file in the backup folder.** SQLite reopens by
   name (above), so the copy and its journal can be redirected by a writer of the share. Rejected (Security, plan review).
5. **`VACUUM INTO` a private `0700` subdirectory of the backup folder.** Holds only where the share enforces POSIX modes; a Synology
   share can grant access through ACLs that ignore them, and no measurement shows which applies. Rejected by the Product Manager in favour of option 6 and its larger space need.
6. **`VACUUM INTO` a staging file in `storage.directory`, checked there, then copied byte for byte into an exclusively created
   `0600` file in the backup folder through its handle** (chosen). Every path SQLite opens lies in the storage directory, which only
   the service's user writes; the backup folder sees only .NET handles.
7. **Check the live database instead of the copy.** Reads the whole live file on the service's connections and proves nothing about
   the file that would be restored. Rejected: the check of the copy covers both.

## Decision

A backup is `VACUUM INTO` a staging file the service created exclusively with mode `0600` in `storage.directory`, read on a
connection of its own (not `query_only`, cancelled by the progress handler) and checked with `PRAGMA integrity_check` on a second
connection opened read-write with `PRAGMA query_only=1` (a `Mode=ReadOnly` connection skips CHECK constraints in the check). Its bytes
are then copied into a temporary file the service created exclusively with mode `0600` in `backup.directory`, through that handle,
flushed to disk, and the temporary file is renamed to its backup name only after its name is confirmed to still be that file. The
staging file is deleted after every attempt. The rules are in [Database maintenance](../areas/database-maintenance.md).

## Consequences

- A backup is compacted and carries the source's `auto_vacuum` mode; its journal mode is `delete` until the backend opens it.
- While a backup reads, checkpoints cannot pass its snapshot, so the `-wal` grows by what is committed meanwhile.
- A backup needs one more database size free on the storage file system for the staging file; the free-space check counts it, with
  `ingest.min_free` left after it.
- The rename by name after the inode check leaves a window in which someone who can write in the backup folder can swap the name;
  the bytes never leave the created file, so the swap reaches only names inside that folder. A file in a folder others can write was
  not necessarily written or checked by the service; the restore guide says to restore only from a folder only the container's user
  can write.
- The copy is two stages (`VACUUM INTO`, then the byte copy); the write criterion is measured while both run, against a bound relative to the same host's alone median (at most 2×, Product Manager, 2026-12-02); measured 1.06× on the reference host.
