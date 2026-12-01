# Spec: Database maintenance and backup

Source: Issue #55
Status: Draft

## Problem

The backend keeps everything in one SQLite file, `vandox.db` in `storage.directory` ([Storage](../../docs/areas/storage.md)). Today
there is no backup function ([Retention and rollups](../../docs/areas/retention.md), *Limits and errors*): the only advice
(`docs/INSTALL.md`, *Next steps*) is to stop the container and copy the file with its `-wal` and `-shm` files. A lost or damaged volume
loses months of history that release v0.3.0 is meant to keep, and damage inside the file is not noticed until a read fails. Retention
frees pages inside the file, but the file never shrinks and nothing runs `VACUUM` (record
[0212](../../docs/decisions/0212-retention-frees-space-inside-the-database-file-not-on-the-volume.md)); the database runs without
`auto_vacuum`, so an operator at the free-space floor `ingest.min_free` can only free space on the volume by hand.

## Scenarios

- S1: Given `backup.directory` names a mounted directory (in the supported deployment the host folder `backups/` bind-mounted at
  `/backups`), when a backup is due, then the service writes a complete, consistent copy of the database there named after its UTC
  creation time, `vandox-<yyyyMMddTHHmmssZ>.db`, with mode `0600`, while ingest, the web UI and retention keep working; the service log
  gets one information line with the file name, its size and the duration.
- S2: Given the copy is written, then SQLite's integrity check runs on the copy before it counts as a backup; only a copy that passes
  gets the backup name. Every file under a backup name has therefore passed the check.
- S3: Given more backups in the directory than `backup.keep`, when a new backup has passed its check, then the oldest beyond
  `backup.keep` are deleted; only files whose names match the backup pattern are ever deleted.
- S4: Given the service starts or keeps running, when the newest backup in the directory is older than `backup.interval` (or there is
  none), then a backup is due; a restart neither skips nor repeats one. After a failed attempt the next one starts 1 hour later at the
  earliest.
- S5: Given the database is in incremental vacuum mode and retention has freed pages inside it, when the free pages exceed a threshold,
  then the service returns them to the volume in bounded steps between other writes, so the file shrinks and an ingest batch waits for
  at most one step.
- S6: Given a new database (no `vandox.db` yet), when the backend creates it, then it is in incremental vacuum mode from the start.
- S7: Given an existing database not in incremental vacuum mode, when the service starts, then it logs one warning that space is not
  returned to the volume until `vandoxd compact` has run with the service stopped, and otherwise works as before.
- S8: Given the service is stopped, when the operator runs `vandoxd compact` (in the supported deployment `docker compose run --rm
  vandoxd compact`, as the upgrade notes show), then the database is switched to incremental vacuum mode and rewritten without free
  pages; the command prints the file size before and after and exits 0. A database already in that mode is reported as such and left
  unchanged, exit 0.
- S9: Given an operator follows the restore guide with a chosen backup file, when the container starts again, then the service opens the
  restored database, migrates it if it is older, and shows the data of the backup's time; the agent resends what its spool still holds.
- S10: Given the overview page (`/`), then a section *Backup* shows, in the page's time, age and size formats
  ([Overview page](../../docs/areas/web-ui-overview.md), *Page and refresh*), refreshed with the page:
  - *Last backup*: `<time> (<age> ago), <file name>, <size>`, from the newest file under a backup name; marked `overdue` when it is
    older than twice `backup.interval`. Without one: `No backup has been made yet.` With backups off (S11): `Backups are off: set
    backup.directory to enable them.` and no other line of the section.
  - *Integrity check*: `passed at <time>` (the newest backup's check), or `failed at <time>: the database may be damaged. See the restore
    guide.` when the newest check failed; `not run yet` without either.
  - Only when the latest attempt failed after the newest backup: `Last attempt failed at <time>: <reason>`, `<reason>` one fixed text per
    cause (E1–E5, E8), never a path beyond the configured directory, a file content or SQLite's message.
  The attempt state is that of the running service; after a restart the section shows what the directory holds until the next attempt.
- S11: Given `backup.directory` is not set (the option's default), then no backup and no integrity check runs, the start-up line says
  backups are off, and the overview shows the line of S10.

## Errors and edge cases

- E1: `backup.directory` is missing, not a directory or not writable for the container's user: the attempt fails with an error line
  naming the cause; the service keeps running and retries (S4). An option that breaks its rule stops the start like every option error.
- E2: The target volume runs full during a backup: the partial file is removed, older backups are kept, an error line is logged.
- E3: Shutdown during a backup: the backup is cancelled within the shutdown deadline and its partial file removed; a partial file never
  stands under a backup name (it is written under a temporary name and renamed only once checked).
- E4: The integrity check of the copy fails: the copy is removed, an error line says the database may be damaged, the overview shows it
  (S10), and older backups are kept (rotation runs only after a backup that passed).
- E5: A backup takes longer than `backup.interval`: backups never overlap; the next is due after the running one ends.
- E6: Another process holds the database (`vandoxd import`, `vandoxd templates`): the backup still reads a consistent snapshot and does
  not block it; a vacuum step that finds the writer busy past the busy timeout is retried at the next tick, like a retention step.
- E7: `backup.directory` equals or lies inside `storage.directory`: refused at start (a copy on the same volume protects nothing and
  eats into `ingest.min_free`).
- E8: A link or non-regular entry in place of a backup or temporary file name: never followed or overwritten; the attempt fails with an
  error line. A file in the directory that does not match the backup pattern is never touched.
- E9: Restore of a backup taken by a newer version into an older build: refused at start like any newer schema
  ([Storage](../../docs/areas/storage.md), *Migrations*); the guide says so.
- E10: Restore with the old `vandox.db-wal` and `vandox.db-shm` still in `storage.directory`: the guide removes them first, because
  SQLite would apply a stale WAL to the restored file.
- E11: `vandoxd compact` while the service runs: it fails after the busy timeout with a message to stop the service first, exit 1, the
  database unchanged. With less free space on the storage volume than the file's size: refused before anything is written, with a
  message naming the space needed, exit 1. Interrupted or failed: the database stays as it was (no half-converted file), exit 1.

## Non-functional requirements

- N1: A backup never blocks ingest: it reads through a snapshot while the writer commits; the write criterion
  ([Storage](../../docs/areas/storage.md), *Write throughput*) holds while a backup runs.
- N2: Memory: a backup, its check, a vacuum step and `vandoxd compact` hold a bounded amount in memory, independent of the file size,
  within the container's 512 MiB limit; none stages a copy of the database in the `tmpfs` on `/tmp`.
- N3: New options: `backup.directory` (default none: backups off), `backup.interval` (`24h`), `backup.keep` (`7`); rules and error texts
  in [Configuration options](../../docs/areas/configuration-options.md). The supported compose file mounts `./backups` at `/backups`
  and the example `vandoxd.yaml` sets `backup.directory: /backups`; the install guide creates the folder owned by `65532:65532`
  (or the `user:` IDs).
- N4: A backup file holds all stored data, logs included: mode `0600`, written only inside `backup.directory`, following no link
  (security area 9). The *Backup* section is behind the web login like every page and shows no file content.
- N5: Log lines: one per backup (success: name, size, duration; failure: cause), one per rotation that deleted files (count), one per
  vacuum pass that freed space (bytes), the warning of S7; counts and file names only, never stored text.
- N6: Compatibility: an existing database of schema 18 keeps working unchanged until `vandoxd compact` runs; nothing converts it at
  start-up.
- N7: Operator environment: the backend runs in Container Manager on the Product Manager's Synology NAS; backups go to a shared folder
  on the same NAS, bind-mounted at `/backups` and owned by the container user `65532`. The Product Manager dry-runs the restore guide
  and `vandoxd compact` on that NAS before the documentation review, and the plan records the backend version used.

## Acceptance criteria

- AC1: With `backup.directory` set, a due backup writes a checked, consistent copy named `vandox-<yyyyMMddTHHmmssZ>.db` with mode `0600`,
  while concurrent batches are stored and acknowledged during the copy (S1, S2, S4, N1, N4).
- AC2: A restored backup opens in the backend with the stored data of the backup's time, and an older schema is migrated (S9, E9).
- AC3: Rotation keeps the newest `backup.keep` backups and deletes only files matching the backup pattern (S3, E8).
- AC4: A failed attempt (missing or unwritable directory, full volume, shutdown, failed integrity check, a link in place of a file)
  leaves no file under a backup name, keeps older backups, logs an error line, leaves the service running, and the next attempt starts
  no sooner than 1 hour later (S4, E1–E5, E8).
- AC5: Backups and checks are off without `backup.directory`; invalid backup options stop the start with the documented error texts;
  the compose file and example configuration enable backups at `/backups` (S11, E1, E7, N3).
- AC6: In incremental vacuum mode, free pages above the threshold are returned to the volume in bounded steps; the file shrinks and an
  ingest batch waits for at most one step; a new database is created in that mode (S5, S6, E6, N2).
- AC7: An existing database not in incremental mode keeps working with the warning of S7; `vandoxd compact` converts and shrinks it with
  the service stopped, and refuses or fails without changing it as E11 says (S7, S8, E11, N2, N6).
- AC8: The overview's *Backup* section shows exactly the lines of S10 for each state: backups off, none yet, a backup, overdue, check
  passed, check failed, latest attempt failed (S10, S11, E4, N4).
- AC9: The restore guide (stop, remove `-wal`/`-shm`, copy the backup to `vandox.db` with owner and mode, start, check) and the upgrade
  notes for `vandoxd compact` give the steps for the supported deployment and pass the Product Manager's dry run (S8, S9, E10, N7).
- AC10: The log lines of N5 are written as documented (N5).

## Out of scope

- Off-site or cloud upload, encryption or compression of backup files (the NAS's own tools handle the share).
- Alerting on a failed backup or check (Telegram, #60); the overview section is the only display.
- A restore function in the web UI or a restore sub-command; the restore is a documented file copy.
- An integrity check of the live database apart from the backup copies.
- Converting an existing database automatically at start-up (Product Manager, OQ3).
- Backups of the agent's spool or state.

## Open questions

- OQ1: Where does the Docker host run, where do backups go, who owns them, and who dry-runs the restore guide? — Answered: the Product
  Manager — a shared folder on the same Synology NAS, bind-mounted at `/backups`, owned by `65532`; the Product Manager dry-runs the
  guide on that NAS and the backend version is recorded (N7).
- OQ2: Is an error line enough, or must the web UI show the last backup's state? — Answered: the Product Manager — the overview page shows
  the state of the last backup and integrity check besides the log lines, kept minimal (S10).
- OQ3: How does an existing database get into incremental vacuum mode? — Answered: the Product Manager — an explicit one-time sub-command run
  with the service stopped, documented in the upgrade notes; new databases are created in incremental mode; no automatic conversion
  (S6–S8, E11).
- OQ4: Backup method (`BackupDatabase` or `VACUUM INTO`)? — Answered: a planning decision (decision record), not a product question;
  either must meet N1 and N2.

## Area documents

- New area `docs/areas/database-maintenance.md` (name final in the plan): the schedule and due rule, file names, the check, rotation,
  failure causes and their texts, the vacuum passes and their bounds, `vandoxd compact`, log lines.
- [Storage](../../docs/areas/storage.md): the backup sentence of *Database file and connections* points to the new area; the
  `auto_vacuum` mode of new and existing files.
- [Retention and rollups](../../docs/areas/retention.md): "nothing runs `VACUUM`" and "no backup function" updated, pointing to the new
  area.
- [Configuration options](../../docs/areas/configuration-options.md): the `backup.*` options.
- [Backend host](../../docs/areas/backend-host.md): the `compact` sub-command, the maintenance service beside retention, the `/backups`
  mount of the compose file.
- [Overview page](../../docs/areas/web-ui-overview.md): the *Backup* section.
- `docs/INSTALL.md`: the backup folder, the restore guide and the upgrade note for `vandoxd compact` (replacing *Back up* of *Next
  steps*).
