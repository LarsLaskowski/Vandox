# Database maintenance

## Scope

What `vandoxd` does to keep its database safe and small: the scheduled backup of `vandox.db` with its integrity check and rotation,
the vacuum passes that return freed pages to the volume, and the sub-command `vandoxd compact` that converts a database made by an
earlier version. The operator who sets the three `backup.*` options, the overview page that shows the state, and the restore and upgrade
steps of `docs/INSTALL.md` rely on it. The options are in [Configuration options](configuration-options.md), the file and its
connections in [Storage](storage.md), the removal of expired data in [Retention and rollups](retention.md).

## Backups

- **Off by default.** Without `backup.directory` no backup and no check runs, and the service logs once at start that backups are off.
- **When.** At start and then every 5 minutes the service scans `backup.directory` and writes a backup when one is due: the newest
  backup is older than `backup.interval` (24h by default), or there is none. A restart neither skips nor repeats a successful backup,
  because the newest backup's name carries its time. Every tick scans, so the overview shows what the directory holds at most 5 minutes
  ago, also while a failure holds the next attempt back. Backups never overlap: the scan, the backup and a vacuum pass run one after the
  other in one loop.
- **After a failure** the next attempt starts one hour later at the earliest, within one run of the service; a restart forgets the
  failure and may retry at once. The hour starts at the failed attempt; a scan that fails counts as a failed attempt and is logged once
  within that hour.
- **Names.** A backup is `vandox-<yyyyMMddTHHmmssZ>.db`, the UTC time the copy started (so the overview's age of a large backup counts from the start of the copy), matched exactly (digits only, no other
  suffix). The file is created with mode `0600`; on a Synology shared folder with ACLs `ls -l` shows `777` and the mode does not apply, the inherited ACL decides (`synoacltool -get <folder>`). A backup being written has the same name plus `.tmp`. Only regular files count; a link, a directory or any other entry
  under such a name is never followed, counted, replaced or deleted. A backup named later than now plus 5 minutes (the clock was set
  back) does not count for the due rule, the display or rotation, and each attempt logs one warning naming it.
- **Method** (record 0234). The service makes a consistent snapshot while ingest, the web UI and retention keep working and the
  writer's lock stays free:
  1. It removes the leftovers of a crash: regular `vandox-….db.tmp` files in the backup directory, and a regular staging file
     `vandox.db.backup` with its `-journal` in `storage.directory`. Such a leftover is removed by the next attempt before the space is
     checked, so it never counts against it; one that cannot be deleted stays for the following attempt. A link or other entry at these names is never followed or removed.
  2. It checks the space (below).
  3. It creates `vandox-<time>.db.tmp` exclusively with mode `0600`: an existing entry fails the attempt, so a link planted there is never
     opened.
  4. It writes the snapshot into the staging file `vandox.db.backup` in `storage.directory` (created exclusively, `0600`) with
     `VACUUM INTO`, on its own connection: SQLite opens paths only in the storage directory, which only the service's user writes.
     Batches committed meanwhile are acknowledged and absent from the snapshot. The snapshot is in the database's `auto_vacuum` mode and holds no free pages.
  5. It checks the staging file with `PRAGMA integrity_check` on a connection with `query_only` on, which checks the CHECK constraints
     and writes nothing. A copy that does not pass is deleted and no rotation runs.
  6. It copies the staging file byte for byte into the temporary file (a 1 MiB buffer, so memory does not depend on the size),
     compares the lengths, flushes it to disk and checks that the temporary name still names the file it created.
  7. It renames the temporary file to its backup name without replacing an entry. Every file under a backup name passed the check.
  8. The staging file and its `-journal` are deleted in every case, and a temporary file that was not renamed is deleted while it is
     still the file this attempt created.

  SQLite writes no file to its temporary directory (`/tmp`, a `tmpfs` in the container) for the snapshot, the check or `compact`; this was
  measured with `strace` against a positive control.
- **Space.** The two directories count as one file system unless the device of both is known and differs *and* the total size of both
  file systems is known and differs (a Synology shared folder is a btrfs subvolume with its own device on the same volume). On one
  file system the free space of `storage.directory` must be at least twice the size of `vandox.db` plus its `-wal` plus `ingest.min_free`
  (the staging copy and the backup file, with the floor left after them); on two, the storage directory needs the size plus
  `ingest.min_free` and the backup directory the size. A free space that cannot be read counts as short. A short attempt writes nothing
  and fails with the cause *not enough free space for a backup*; ingest keeps storing. So a backup never brings ingest to its floor.
  While one runs, the backups and the database take about `backup.keep` + 2 times the database on one volume; afterwards `backup.keep`
  times.
- **Rotation.** After a written backup the service keeps the newest `backup.keep` backups (1 to 100, 7 by default) and deletes the older
  ones, only regular files matching the backup name, each re-checked right before it is deleted. It logs the count when it deleted any.
  A failure of the rescan or of a deletion after the rename leaves the backup written (its line stays) and is a failed attempt with the
  cause *the backup directory is not writable* and the exception's message.
- **Shutdown** cancels a running backup at the next block or statement and removes the partial file; the cause is *interrupted*.
- **Residual.** Whoever can write the backup directory can place files under backup names and race the final rename. A backup is only
  as trustworthy as that folder: restore from a folder only the container's user can write (`docs/INSTALL.md`).

### Causes of a failed attempt

Each failed attempt logs one error line with its cause and sets the overview's *Last attempt failed* line. Texts:

| Cause | Text | When |
| ----- | ---- | ---- |
| directory missing | the backup directory is missing or not a directory | the scan or a write finds no directory |
| directory not writable | the backup directory is not writable | permission denied, or a failed rotation after the rename |
| not enough space | not enough free space for a backup | the space rule above |
| volume full | a volume ran full (the backup folder's volume or the storage directory's volume) | a write to the backup file fails with `ENOSPC` or `EDQUOT`, or the staging copy in the storage directory fails that way or SQLite reports a full volume while writing it |
| check failed | the integrity check failed: the database may be damaged | the copy did not pass the check |
| in the way | a link or another entry is in the way of a backup file | an entry at the backup or temporary name, or the temporary name no longer names its file |
| interrupted | interrupted by the service's stop | the shutdown cancelled the attempt |
| database error | the database could not be read | any other SQLite error, or an I/O error on the staging copy in the storage directory |
| write error | the backup file could not be written | any other I/O error on the backup file, a copy whose length differs included |

## Vacuum

- **A new database is created in incremental vacuum mode** (`auto_vacuum=INCREMENTAL`, set before the first page is written). A database
  made by an earlier version is not converted at start: it keeps working, and the service logs one warning at start that space is not
  returned to the volume until `vandoxd compact` has run with the service stopped.
- **Passes.** At start and every 5 minutes, after the backup check, a pass releases free pages when they add up to at least 16 MiB
  (free pages times the page size), in at most 16 steps of at most 2,048 pages. A step is one writer transaction that runs
  `PRAGMA incremental_vacuum(N)` to the end of its statement, which releases all `N` pages (or all free ones, if fewer); an ingest batch
  waits for at most one step. After the steps the pass tries `wal_checkpoint(TRUNCATE)` without waiting for a reader.
- **Checkpoint.** Released pages leave the file only at a completed checkpoint, which also empties the `-wal`. A checkpoint a reader (such as
  a running backup) blocks stays pending: the next pass retries it before any step, and a pass whose checkpoint is still blocked ends
  there. After a completed checkpoint, `vandox.db` and its `-wal` together take less space on the volume.
- A step that finds the writer busy past the busy timeout ends the pass with a warning; any other store error ends it with an error line;
  the next tick tries again. A pass that released pages logs the bytes.

## `vandoxd compact`

`vandoxd [flags] compact [-config file]` converts a database that is not in incremental vacuum mode: it rewrites it without free pages in
that mode and prints the size before and after. It runs only with the service stopped.

- **Checks, in order.** `vandox.db` (and its `-wal` and `-shm`, when present) must be regular files, never links. `vandox.db` must belong to the user running the command
  (`vandox.db belongs to another user; run compact as the container's user`), because a copy made by another user would lock the
  service out. It takes an exclusive lock: a running service makes it fail after 2 seconds (`the database is in use; stop the service first`).
  It removes a stale regular `vandox.db.compact` and its `-journal`. A database already in the mode is reported and left unchanged.
- **Space.** The storage volume needs the size of `vandox.db` plus `-wal`, plus the pointer-map pages the mode adds: with page size `P`
  and `B` bytes, `B + P × (⌈(B / P) / (P / 5)⌉ + 1)`. Less, or an unreadable free space, refuses before anything is written and names the
  need (`compact needs space`).
- **Method.** It empties the `-wal` with `wal_checkpoint(TRUNCATE)`, sets the mode, writes and checks the copy as for a backup into
  `vandox.db.compact`, empties the `-wal` again and replaces `vandox.db` with the copy while the lock is held. A `-wal` that cannot be
  emptied refuses (`the write-ahead log could not be emptied; the database is unchanged`), and a copy that fails its check is deleted
  (`the integrity check of the compacted copy failed; the database is unchanged`). Every refusal and failure leaves `vandox.db` as it was.
- **Output.** Standard output holds `Size before:         <n> bytes` and `Size after:          <n> bytes`, or `The database is already in incremental vacuum mode; nothing to do.`; exit 0. Every
  refusal and failure exits 1 with an error line on the log; an interruption of the command logs a warning and exits 1.

## Log lines

The service writes these lines of the service log ([Backend host](backend-host.md), *Logging*); names, counts and sizes only, never
stored text. `compact` writes its lines with the logger `vandoxd`, the rest with `maintenance`.

| Event | Level | `msg` and attributes | When |
| ----- | ----- | -------------------- | ---- |
| 87 | information | `backups off` | at start, without `backup.directory` |
| 88 | information | `backups on`: `Directory`, `Interval`, `Keep`, `SameVolume` | at the first check; `SameVolume` is the result of the space rule's test |
| 89 | information | `backup written`: `File`, `Bytes`, `Seconds` | a backup got its name |
| 90 | error | `backup failed`: `Cause`, `Error` | a failed attempt; `Error` is the exception's message, or the cause's text above when the attempt failed without one (a failed check, short space, an entry in the way, a stop) |
| 91 | information | `backups rotated`: `Deleted` | rotation deleted at least one file |
| 92 | warning | `backup named in the future`: `File` | each attempt, per such file |
| 93 | warning | `vacuum mode not incremental`: `Remedy` | at start, database not in the mode; `Remedy` is `space is not returned to the volume until vandoxd compact has run with the service stopped` |
| 94 | information | `vacuum released`: `Bytes` | a pass released pages |
| 95 | warning | `vacuum step busy` | a step found the writer busy |
| 96 | error | `vacuum step failed`: `Error` | any other store error of a vacuum step or of the mode check |
| 97 | error | `compact failed`: `Error` | `compact` refused or failed |
| 98 | error | `compact needs space`: `Needed`, `Available` | too little space; `Available` is -1 when unknown |
| 99 | warning | `compact interrupted` | the command was interrupted |

## Limits and errors

- `backup.directory` equal to or inside `storage.directory`, a relative or unclean path, a malformed interval or keep count stop the
  start with the texts in [Configuration options](configuration-options.md).
- A missing, unwritable or full backup directory fails the attempt, not the service.
- The overview shows only fixed texts and generated names, never file content or an exception message
  ([Overview page](web-ui-overview.md)).

## Related decisions

- [`decisions/0234-backups-are-made-with-vacuum-into-a-staging-file-in-the-storage-directory-and-copied-into-an-exclusively-created-file.md`](../decisions/0234-backups-are-made-with-vacuum-into-a-staging-file-in-the-storage-directory-and-copied-into-an-exclusively-created-file.md) — why a backup is made in a staging file in the storage directory and copied into an exclusively created file.
- [`decisions/0235-free-pages-are-returned-by-incremental-vacuum-in-bounded-steps-and-an-existing-database-converts-only-through-vandoxd-compact.md`](../decisions/0235-free-pages-are-returned-by-incremental-vacuum-in-bounded-steps-and-an-existing-database-converts-only-through-vandoxd-compact.md) — why free pages go back in bounded steps and an existing database converts only through `compact`.
- [`decisions/0212-retention-frees-space-inside-the-database-file-not-on-the-volume.md`](../decisions/0212-retention-frees-space-inside-the-database-file-not-on-the-volume.md) — why retention frees pages inside the file.

## Not here

- The options and their error texts: [Configuration options](configuration-options.md).
- The *Backup* section of the start page: [Overview page](web-ui-overview.md).
- The restore, mount and upgrade steps, and the space an operator plans: `docs/INSTALL.md` (*Back up and restore*, *Upgrade*).
- The file, its pragmas and migrations: [Storage](storage.md); the removal of expired data: [Retention and rollups](retention.md).

## Implementation

`Vandox.Backend`: `MaintenanceService` (the loop), `BackupRunner`, `BackupFolder`, `BackupStatus`, `VacuumRunner`, `CompactCommand`.
`Vandox.Storage`: `DatabaseCopy` (staging copy and check), `DatabaseCompactor`, `SqliteStore` (`IMaintenanceStore`). `Vandox.Core`:
`BackupConfig`, `FileProbe`. While a backup runs, the median batch time of the write scenario stays at most twice its median without a backup on the
same host (`docs/BENCHMARKS.md`, *Backup*); `tools/Vandox.StorageBenchmark --backup` shows the backup's own effect.
