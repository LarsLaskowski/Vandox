# 0234: Backups are written with VACUUM INTO through the handle of an exclusively created file and checked before they are named

- **Status:** Proposed
- **Date:** 2026-12-01
- **Area:** Database maintenance
- **Source:** Issue #55
- **Supersedes:** —

## Context

Issue #55 asks for a scheduled online backup of `vandox.db` while ingest, the web UI and retention keep working, to a host folder
(a NAS shared folder bind-mounted at `/backups`), with rotation and an integrity check. The database runs in WAL mode with one writer
and query-only readers ([Storage](../areas/storage.md)). The container has a read-only root and `/tmp` as a `tmpfs` in its 512 MiB
memory limit. The backup folder is writable by others with access to the share, so the service must not write through a link
someone placed there. Probes with SQLite 3.53 (the bundled e_sqlite3 is 3.53.4) showed that `VACUUM INTO` follows a symbolic link
at its target name and creates the link's target, that it refuses to run on a `query_only` connection, and that it reads one
snapshot while another connection commits.

## Options considered

1. **SQLite's online backup API (`SqliteConnection.BackupDatabase`).** Copies pages as they are, free pages included, so a backup is
   as large as the file; the destination is a SQLite connection opened by name, with the same link problem. Rejected.
2. **Copy `vandox.db` and its `-wal` as files after a checkpoint.** Needs the writer held for the whole copy to be consistent, which
   pauses ingest. Rejected.
3. **`VACUUM INTO` the target path.** A compacted, consistent copy from one read transaction; follows a link at the target name.
   Rejected for the path form.
4. **`VACUUM INTO` the `/proc/self/fd/<n>` path of a temporary file the service created exclusively with mode `0600`** (chosen):
   the copy goes into the very file the service created, whatever later happens to its name. The copy is checked with
   `PRAGMA integrity_check` through the same handle, flushed to disk, and only then renamed to its backup name after the name is
   confirmed to still be that file. Outside Linux (development only) the temporary path itself is used.
5. **Check the live database instead of the copy.** Reads the whole live file on the service's connections and proves nothing about
   the file that would be restored. Rejected: the check of the copy covers both.

## Decision

A backup is `VACUUM INTO` through the open handle of an exclusively created temporary file in `backup.directory`, read on a
connection of its own (not `query_only`, cancelled by the progress handler), checked with `PRAGMA integrity_check` and renamed to
its backup name only when the check passes. The rules are in [Database maintenance](../areas/database-maintenance.md).

## Consequences

- A backup is compacted and carries the source's `auto_vacuum` mode; its journal mode is `delete` until the backend opens it.
- While a backup reads, checkpoints cannot pass its snapshot, so the `-wal` grows by what is committed meanwhile.
- The rename by name after the inode check leaves a window in which someone who can write in the backup folder can swap the name;
  the copy itself never leaves the created file, so the swap reaches only names inside that folder.
- The `/proc/self/fd` form needs `/proc`, which the container has; the CI smoke test runs a backup in the container.
