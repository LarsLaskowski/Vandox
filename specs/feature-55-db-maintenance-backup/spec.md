# Spec: Database maintenance and backup

Source: Issue #55
Status: Draft

## Problem

The backend keeps everything in one SQLite file, `vandox.db` in `storage.directory` ([Storage](../../docs/areas/storage.md)). Today
there is no backup function ([Retention and rollups](../../docs/areas/retention.md), *Limits and errors*): the only advice is "a copy
of the file together with its `-wal` and `-shm` files", which, taken while the service writes, can give an inconsistent set, and the
operator has to stop the container to be safe. A lost or damaged volume loses months of history that release v0.3.0 is meant to keep.
Damage inside the file is not noticed until a read fails. Retention frees pages inside the file but the file never shrinks and nothing
runs `VACUUM` (record [0212](../../docs/decisions/0212-retention-frees-space-inside-the-database-file-not-on-the-volume.md)); the
database runs without `auto_vacuum`, so an operator at the free-space floor `ingest.min_free` can only free space on the volume by hand.

## Scenarios

- S1: Given `backup.directory` names a mounted directory (a NAS shared folder bind-mounted into the container), when a backup is due,
  then the service writes a complete, consistent copy of the database there under a name with its UTC creation time
  (`vandox-<yyyyMMddTHHmmssZ>.db`), with mode `0600`, while ingest, the web UI and retention keep working; the service log gets one
  information line with the file name, its size and the duration.
- S2: Given a backup was written, when the service checks it, then the copy passes SQLite's integrity check before it counts as a
  backup; a copy that fails is removed and logged as an error (E4).
- S3: Given more verified backups in the directory than `backup.keep`, when a new backup has been verified, then the oldest ones beyond
  `backup.keep` are deleted; only files whose names match the backup pattern are ever deleted.
- S4: Given the service starts or keeps running, when the newest verified backup in the directory is older than `backup.interval`
  (or there is none), then a backup is due; a restart therefore neither skips nor repeats a backup.
- S5: Given retention has freed pages inside the file, when the free pages exceed a threshold, then the service returns them to the
  volume in bounded steps between other writes, so the file shrinks and an ingest batch waits for at most one step.
- S6: Given an operator follows the restore guide with a chosen backup file, when the container starts again, then the service opens
  the restored database, migrates it if it is older, and shows the data of the backup's time; agents resend what their spools still
  hold.
- S7: Given `backup.directory` is not set (the default), then no backup runs and the start-up line says backups are off.

## Errors and edge cases

- E1: `backup.directory` is missing, not a directory or not writable for the container's user: the backup fails with an error line
  naming the reason (never a file's content); the service keeps running and retries at the next check. A configuration error
  (not an absolute, clean path) stops the start like every option error.
- E2: The target volume runs full during a backup: the partial file is removed, older backups are kept, an error line is logged.
- E3: Shutdown during a backup: the backup is cancelled within the shutdown deadline and its partial file removed; no partial file is
  ever left under a backup name (it is written under a temporary name and renamed only once verified).
- E4: The integrity check of the copy fails: the copy is removed, an error line says the database may be damaged, older backups are
  never rotated away by a failed run (rotation counts only verified backups).
- E5: A backup takes longer than `backup.interval`: backups never overlap; the next one is due after the running one ends.
- E6: Another process holds the database (`vandoxd import`, `vandoxd templates`): the backup still reads a consistent snapshot and does
  not block that process; a maintenance step that finds the writer busy past the busy timeout is retried at the next tick, like a
  retention step.
- E7: `backup.directory` equals or lies inside `storage.directory`: refused at start (a copy on the same volume protects nothing and
  eats into `ingest.min_free`).
- E8: A link or non-regular entry in place of a backup or temporary file name: never followed or overwritten; that run fails with an
  error line.
- E9: Restore of a backup taken by a newer version into an older build: refused at start like any newer schema
  ([Storage](../../docs/areas/storage.md), *Migrations*); the guide says so.
- E10: Restore with the old `vandox.db-wal` and `vandox.db-shm` still in `storage.directory`: the guide removes them first, because
  SQLite would apply a stale WAL to the restored file.

## Non-functional requirements

- N1: A backup never blocks ingest: it reads through a snapshot while the writer commits; the write path's criterion
  ([Storage](../../docs/areas/storage.md), *Write throughput*) holds while a backup runs.
- N2: Memory: a backup and a maintenance step hold a bounded amount in memory, independent of the file size, within the container's
  512 MiB limit.
- N3: New options with defaults: `backup.directory` (none: backups off), `backup.interval` (`24h`), `backup.keep` (`7`); their rules
  and error texts in [Configuration options](../../docs/areas/configuration-options.md).
- N4: A backup file holds all stored data, logs included: mode `0600`, owned by the container's user, written only inside
  `backup.directory`, following no link (security area 9).
- N5: Log lines: one per backup (success with name, size, duration; failure with reason), one per rotation that deleted files (count),
  one per maintenance pass that freed space (pages or bytes); counts and file names only, never stored text.
- N6: Compatibility: an existing database of schema 18 keeps working; how it gets into incremental `auto_vacuum` mode is OQ3.
- N7: Operator environment (target host, where backups go, who dry-runs the guide): OQ1.

## Acceptance criteria

- AC1: With `backup.directory` set, a due backup writes a verified, consistent copy named `vandox-<yyyyMMddTHHmmssZ>.db` with mode
  `0600`, while concurrent batches are stored and acknowledged during the copy (S1, S2, S4, N1, N4).
- AC2: A restored backup opens in the backend with the same stored data as at the backup's time, and an older schema is migrated (S6,
  E9).
- AC3: Rotation keeps the newest `backup.keep` verified backups and deletes only files matching the backup pattern (S3, E4).
- AC4: A failed backup (missing or unwritable directory, full volume, shutdown, failed integrity check, a link in place of a file)
  leaves no file under a backup name, keeps older backups, logs an error line and leaves the service running (E1–E5, E8).
- AC5: Backups are off without `backup.directory`; invalid backup options stop the start with the documented error texts (S7, E1, E7,
  N3).
- AC6: Free pages above the threshold are returned to the volume in bounded steps; the file shrinks and an ingest batch waits for at
  most one step; an existing schema-18 database keeps working (S5, E6, N2, N6).
- AC7: The restore guide gives the steps for the supported deployment (stop, remove `-wal`/`-shm`, copy the backup to `vandox.db` with
  owner and mode, start, check) and is dry-run as OQ1 answers (S6, E10, N7).
- AC8: The log lines of N5 are written as documented (N5).

## Out of scope

- Off-site or cloud upload, encryption or compression of backup files (the NAS's own tools handle the share).
- Showing backup status in the web UI or alerting on a failed backup, unless OQ2 is answered otherwise.
- A restore function inside the web UI or a sub-command that restores; the restore is a documented file copy.
- Backups of the agent's spool or state.

## Open questions

- OQ1: Where does the PM's Docker host run, and where do backups go: a shared folder on the same Synology NAS (bind mount) or a share
  of another device mounted on the host (CIFS/NFS)? Which user owns it (65532 or the `user:` IDs of INSTALL.md)? Who dry-runs the
  restore guide, on which host and version? — open, escalated.
- OQ2: Is a failing backup or integrity check enough as an error line in the service log, or must the overview page show the last
  backup's state? — open, escalated (Lead recommendation: log lines only; UI status and alerting with the notification feature).
- OQ3: Incremental vacuum needs `auto_vacuum=INCREMENTAL`, which an existing database gets only through one full `VACUUM` (the file
  rewritten under the writer lock, minutes on the reference host by record 0212's estimate, free space of the file's size). Automatic
  once at start-up (ingest pauses, agents spool), or an explicit sub-command the operator runs while the service is stopped? —
  open, escalated (Lead recommendation: new databases are created in incremental mode; an existing one is converted by an explicit
  sub-command documented in the upgrade notes).
- OQ4: Backup method (`BackupDatabase` or `VACUUM INTO`) — Answered: a planning decision (record), not a product question; either
  must meet N1 and N2.

## Area documents

- New area `docs/areas/database-maintenance.md` (name final in the plan): the schedule and due rule, file names, verification,
  rotation, failure behavior, the maintenance passes and their bounds, log lines.
- [Storage](../../docs/areas/storage.md): the backup sentence of *Database file and connections* points to the new area;
  `auto_vacuum` mode.
- [Retention and rollups](../../docs/areas/retention.md): "nothing runs `VACUUM`" and "no backup function" updated, pointing to the
  new area.
- [Configuration options](../../docs/areas/configuration-options.md): the `backup.*` options.
- [Backend host](../../docs/areas/backend-host.md): the maintenance service beside retention, the backup mount in the compose file.
- `docs/INSTALL.md` (or a new `docs/RESTORE.md`): enabling backups and the restore guide.
