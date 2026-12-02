# Spec: Database maintenance and backup

Source: Issue #55
Status: Approved by Product Manager

## Problem

The backend keeps everything in one SQLite file, `vandox.db` ([Storage](../../docs/areas/storage.md)). There is no backup function;
`docs/INSTALL.md` (*Next steps*) only says to stop the container and copy the file with its `-wal` and `-shm`. A lost or damaged volume
loses the months of history v0.3.0 is meant to keep, and damage inside the file goes unnoticed until a read fails. Retention frees pages
inside the file, but it never shrinks: the database has no `auto_vacuum` (record
[0212](../../docs/decisions/0212-retention-frees-space-inside-the-database-file-not-on-the-volume.md)), so an operator at
`ingest.min_free` can free space only by hand.

## Scenarios

- S1: Given `backup.directory` names a mounted directory (a host folder bind-mounted at `/backups`), when a backup is due,
  then the service writes a consistent copy there named `vandox-<yyyyMMddTHHmmssZ>.db` (UTC creation time), mode `0600`, while
  ingest, the web UI and retention keep working, and logs the name, size and duration.
- S2: SQLite's integrity check runs on the copy before it gets the backup name, so every file under a backup name passed it.
- S3: When a new backup passed its check, the oldest backups beyond `backup.keep` are deleted; only files matching the backup pattern
  are ever deleted.
- S4: A backup is due when the newest backup in the directory is older than `backup.interval`, or there is none; a restart neither skips
  nor repeats a successful one. Within one run of the service, the attempt after a failed one starts 1 hour later at the earliest; a
  restart forgets the failure and may retry at once.
- S5: Given the database is in incremental vacuum mode and its free pages exceed a threshold, the service releases them in bounded steps
  between other writes; once a checkpoint completes, `vandox.db` and its `-wal` together take less space on the storage file system,
  and after each pass the `-wal` is truncated or bounded (the bound is the plan's). A checkpoint a running backup blocks completes at a
  later pass. An ingest batch waits for at most one step.
- S6: A new database is created in incremental vacuum mode.
- S7: An existing database not in that mode works as before; the service logs one warning at start that space is not returned to the
  volume until `vandoxd compact` has run with the service stopped.
- S8: With the service stopped, `vandoxd compact` (run as the upgrade notes show) switches the database to incremental vacuum mode and
  rewrites it without free pages, prints the size before and after, exit 0; a database already in that mode is reported and left
  unchanged, exit 0.
- S9: After the restore guide's steps with a chosen backup, the service opens the restored database, migrates an older schema and shows
  the data of the backup's time. Records the backend acknowledged after the backup are gone from the agent's spool, so its next batch
  opens a `sequence_missing` gap over that period ([Storage writing](../../docs/areas/storage-writing.md), *Sequence gaps*); the guide
  says so.
- S10: The overview page (`/`) shows a section *Backup* in the page's time, age and size formats
  ([Overview page](../../docs/areas/web-ui-overview.md), *Page and refresh*), refreshed with the page:
  - *Last backup*: `<time> (<age> ago), <file name>, <size>` of the newest file under a backup name, marked `overdue` when older than
    twice `backup.interval`; without one `No backup has been made yet.`; with backups off only `Backups are off: set backup.directory
    to enable them.`
  - *Integrity check*: `passed at <time>`, the time in the newest backup's name (also after a restart); `failed at <time>: the database
    may be damaged. See the restore guide.` when the latest check failed; `not run yet` otherwise.
  - Only when the latest attempt failed after the newest backup: `Last attempt failed at <time>: <reason>`, one fixed text per cause
    (E1–E5, E8, E12), never SQLite's message or file content.
  Failures are held by the running service; after a restart the section shows what the directory holds until the next attempt.
- S11: Without `backup.directory` (the option's default) no backup and no check runs, and the service logs at start that backups are off.

## Errors and edge cases

- E1: `backup.directory` missing, not a directory or not writable: the attempt fails with an error line naming the cause; the service
  keeps running (S4). An option breaking its rule stops the start like every option error.
- E2: The volume runs full during a backup: the partial file is removed, older backups kept, an error line logged.
- E3: Shutdown during a backup cancels it within the shutdown deadline and removes the partial file; a copy is written under a
  temporary name and renamed only once checked.
- E4: The check of the copy fails: the copy is removed, an error line says the database may be damaged, the overview shows it, and no
  rotation runs.
- E5: A backup longer than `backup.interval`: backups never overlap.
- E6: Another process holds the database (`vandoxd import`, `vandoxd templates`): the backup still reads a consistent snapshot; a vacuum
  step that finds the writer busy past the busy timeout is retried at the next tick.
- E7: `backup.directory` equal to or inside `storage.directory`: refused at start, because the backup would sit in the data directory
  whose database files a restore replaces.
- E8: A link or non-regular entry in place of a backup or temporary name is never followed or overwritten; the attempt fails with an
  error line. Files not matching the backup or temporary pattern are never touched.
- E9: A backup of a newer version restored into an older build is refused at start like any newer schema
  ([Storage](../../docs/areas/storage.md), *Migrations*); the guide says so.
- E10: The guide removes the old `vandox.db-wal` and `vandox.db-shm` before the restore, because SQLite would apply a stale WAL.
- E11: `vandoxd compact` while the service runs fails after the busy timeout with a message to stop the service, exit 1. With less free
  space on the storage file system than its method needs (a multiple of the file size, at most two, stated in the area document) it is
  refused before writing, naming the space needed, exit 1. Interrupted or failed, the database stays as it was, exit 1.
- E12: A backup is made and checked as a staging copy in `storage.directory` and then copied to the backup file system (record 0234).
  Before writing, an attempt needs free space of at least `vandox.db` plus `-wal` on the storage file system with `ingest.min_free`
  left after it, and the same size again on the backup file system; when the two are one file system (usual on the Synology NAS, and
  assumed unless shown otherwise), both copies and `ingest.min_free` on it. So a backup never brings ingest to its floor. Otherwise it
  is refused before writing, cause `not enough free space for a backup`. The install guide states the space backups take: about
  `backup.keep` + 2 times the database while one runs, `backup.keep` after it.
- E13: A temporary or staging file left by a crash (the service's patterns and SQLite's `-journal` of the staging file, named in the
  area document) is removed by the next attempt when it is a regular file, never through a link.
- E14: A backup named later than now plus 5 minutes (clock set back) does not count for the due rule, the display or rotation; each
  attempt logs one warning naming it.

## Non-functional requirements

- N1: A backup never blocks ingest; while one runs, the median batch time of the write scenario ([Storage](../../docs/areas/storage.md), *Write throughput*) is at most twice its median without a backup on the same host.
- N2: A backup, its check, a vacuum step and `vandoxd compact` hold memory independent of the file size, within the 512 MiB container
  limit, and stage no copy of the database in the `tmpfs` on `/tmp`.
- N3: New options `backup.directory` (default none: off), `backup.interval` (`24h`), `backup.keep` (`7`), with rules and error texts in
  [Configuration options](../../docs/areas/configuration-options.md). The compose file and the `docker run` command of
  `docs/INSTALL.md` (step 4, *Without Compose*) mount `./backups` at `/backups`, the example `vandoxd.yaml` sets
  `backup.directory: /backups`, and the install guide creates the folder owned by the container's user (`65532:65532`, or the
  `user:`/`--user` IDs).
- N4: A backup holds all stored data: mode `0600`, only inside `backup.directory`, following no link (security area 9). The section is
  behind the web login and shows no file content.
- N5: Log lines: one per backup (success: name, size, duration; failure: cause), one per rotation that deleted files (count), one per
  vacuum pass that freed space (bytes), the warning of S7 and of E14; names and counts only, never stored text.
- N6: An existing schema-18 database keeps working unchanged until `vandoxd compact` runs; nothing converts it at start-up.
- N7: The backend runs on the Product Manager's Synology NAS in a container set up by hand, without Compose; SSH with `sudo` is
  available. Assumed from `docs/INSTALL.md` (step 4, *Without Compose*): it matches that `docker run` command, with a host directory
  bind-mounted at `/data` and possibly `--user`. Backups go to a shared folder on that NAS, bind-mounted at `/backups`, owned by the
  user the container runs as. The image has no shell, so every step runs on the NAS over SSH: `docker stop`/`docker start`, file steps
  on the host directories, `vandoxd compact` as a one-off `docker run --rm` of the image with the container's user and mounts, and
  adding the `/backups` mount means re-creating the container (`docker rm`, then the `docker run` command with the new `-v`). The
  Product Manager dry-runs this variant before the documentation review; the plan records the backend version and the container's
  actual data mount and user, and a mismatch with the assumption is fixed in the guide before review.

## Acceptance criteria

- AC1: With `backup.directory` set, a due backup writes a checked, consistent copy named `vandox-<yyyyMMddTHHmmssZ>.db`, mode `0600`,
  while batches are stored and acknowledged during the copy (S1, S2, S4, N1, N4).
- AC2: A restored backup opens with the stored data of the backup's time, an older schema is migrated, and an agent batch numbered past
  the backup's highest stored number opens a `sequence_missing` gap over the missing numbers (S9, E9).
- AC3: Rotation keeps the newest `backup.keep` backups and deletes only files matching the backup pattern (S3, E8).
- AC4: A failed attempt (missing or unwritable directory, full volume, shutdown, failed check, a link in place of a file) leaves no file
  under a backup name, keeps older backups, logs an error line, leaves the service running, and the next attempt starts no sooner than
  1 hour later within the same run; a stale temporary file is removed by the next attempt (S4, E1–E5, E8, E13).
- AC5: Backups and checks are off without `backup.directory`; invalid options stop the start with the documented texts; the compose
  file, the `docker run` command of `docs/INSTALL.md` and the example configuration enable backups at `/backups` (S11, E1, E7, N3).
- AC6: In incremental vacuum mode, free pages above the threshold are released in bounded steps; after a completed checkpoint the free
  space of the storage file system has grown by the released pages and the `-wal` is within its bound; an ingest batch waits for at
  most one step; a new database is created in that mode (S5, S6, E6, N2).
- AC7: An existing database not in that mode keeps working with the warning of S7; `vandoxd compact` converts and shrinks it with the
  service stopped, and refuses or fails without change as E11 says, the space refusal tested at its threshold (S7, S8, E11, N2, N6).
- AC8: The *Backup* section shows exactly the lines of S10 for each state: off, none yet, a backup, overdue, check passed, check failed,
  latest attempt failed (S10, S11, E4, N4).
- AC9: The restore guide (stop, remove `-wal`/`-shm`, copy the backup to `vandox.db` with owner and mode, start, check) and the upgrade
  notes for `vandoxd compact` give the steps for both setups of OQ5, the `docker run` variant passing the Product Manager's dry run
  (S8, S9, E10, N7).
- AC10: The log lines of N5 are written as documented (N5).
- AC11: An attempt short of the space E12 requires, on the storage file system and on another one, is refused before writing with its
  cause while ingest keeps storing; a backup named in the future is handled as E14 says (E12, E14).

## Out of scope

- Off-site upload, encryption or compression of backups (the NAS's own tools handle the share).
- Alerting on a failed backup or check (Telegram, #60); the overview section is the only display.
- A restore in the web UI or a restore sub-command; the restore is a documented file copy.
- An integrity check of the live database apart from the backup copies.
- Converting an existing database automatically at start-up (OQ3).
- Backups of the agent's spool or state.

## Open questions

- OQ1: Where do backups go, owned by whom, and who dry-runs the guide? — Answered: the Product Manager — a shared folder on the same
  Synology NAS at `/backups`, owned by `65532` (the container's user; with `--user`, those IDs, N7); the Product Manager dry-runs it
  there, the backend version recorded (N7).
- OQ2: Must the web UI show the backup state? — Answered: the Product Manager — the overview shows the last backup and integrity check
  besides the log lines, kept minimal (S10).
- OQ3: How does an existing database get into incremental vacuum mode? — Answered: the Product Manager — a one-time sub-command with the
  service stopped, in the upgrade notes; new databases start in that mode; no automatic conversion (S6–S8, E11).
- OQ4: `BackupDatabase` or `VACUUM INTO`? — Answered: a planning decision (record); either must meet N1 and N2.
- OQ5: Which setup runs on the NAS, and which must the restore guide and the `vandoxd compact` steps cover? `docs/INSTALL.md` (step 4)
  supports the compose command line, a Container Manager project and `docker run` (or a wizard) with `./data`; the compose file defaults
  to the named volume `vandox-data` (under Docker's own directory, writable only as root or through a helper container), `./data` with
  `user:` is the alternative. Does the NAS offer SSH and `sudo`? — Answered: the Product Manager — the container was set up by hand,
  without Compose; SSH with `sudo` is available. The guide and the upgrade notes cover the `docker run` (or wizard) setup of
  `docs/INSTALL.md` with a host data directory, dry-run by the Product Manager (N7), and the compose file, the supported deployment
  (`docs/areas/backend-host.md`), with the named volume and `./data`; the compose steps are not dry-run and say so.

## Area documents

- New `docs/areas/database-maintenance.md` (name final in the plan): due rule, names and temporary pattern, check, rotation, causes and
  texts, vacuum passes and bounds, `vandoxd compact`, log lines.
- [Storage](../../docs/areas/storage.md): the backup sentence points there; the `auto_vacuum` mode of new and existing files.
- [Retention and rollups](../../docs/areas/retention.md): "nothing runs `VACUUM`" and "no backup function" updated.
- [Configuration options](../../docs/areas/configuration-options.md): `backup.*`.
- [Backend host](../../docs/areas/backend-host.md): `compact`, the maintenance service, the `/backups` mount.
- [Overview page](../../docs/areas/web-ui-overview.md): the *Backup* section.
- `docs/INSTALL.md`: the backup folder, the restore guide and the `vandoxd compact` upgrade note (replacing *Back up* of *Next steps*).

## Challenge

Devil's Advocate, spec challenge (2 major, 7 minor):

1. Major — backups on the same file system as the database can bring ingest to `ingest.min_free`; E7 refuses only a directory inside
   `storage.directory`. Accepted: E12 adds the free-space check before writing (the database size, plus `ingest.min_free` left free
   when the backup file system is that of `storage.directory`), its own cause on the overview and in the log, and the space the
   install guide states; AC11 tests both file-system cases. E7 keeps the refusal with a corrected reason.
2. Major — the restore guide and `vandoxd compact` depend on the NAS setup (Container Manager project or compose command line, named
   volume or `./data`, `user:`, SSH and `sudo`), since the chiseled image has no shell. Accepted: OQ5 asks the Product Manager; N7
   and AC9 name steps per setup once answered.
3. Minor — "the file shrinks" passes a build that frees nothing in WAL mode (no `journal_size_limit` in `SqliteStore`; moved pages go
   to the `-wal`, and a backup's read can block the checkpoint). Accepted: S5 and AC6 state the result as free space of the storage
   file system after a completed checkpoint, with the `-wal` truncated or bounded after each pass and a blocked checkpoint completed
   later.
4. Minor — E11's space rule is too low for a full rewrite. Accepted: the need is the plan's method's, at most twice the file size,
   stated in the area document; AC7 tests the refusal at that threshold.
5. Minor — a temporary file left by a crash would stay forever. Accepted: E13; AC4 tests it.
6. Minor — S4's 1-hour pause contradicted the attempt state held only in the running service. Accepted: S4 and AC4 say "within one
   run of the service"; a restart may retry at once.
7. Minor — a backup named in the future stops the schedule. Accepted: E14; AC11 tests it.
8. Minor — the source of "passed at <time>" after a restart. Accepted: S10 says it is the time in the newest backup's name.
9. Minor — after a restore, numbers the backend acknowledged after the backup are gone from the agent's spool. Accepted: S9 and the
   guide say the period appears as a `sequence_missing` gap; AC2 checks that a batch after the restore opens it.

## Amendments

| Criterion | Change | Reason | Step | Decided by |
| --------- | ------ | ------ | ---- | ---------- |
| AC11 | The space of E12 also counts the staging copy on the storage file system (with `ingest.min_free` after it); two file systems count as one unless shown different. The install guide's figure becomes `backup.keep` + 2 while a backup runs. | Security plan review: SQLite reopens a `/proc/self/fd` target by name, so the copy is made in the storage directory (record 0234); `st_dev` differs between Synology subvolumes of one volume. | 2b Plan revise | Product Manager |
| N1 (in AC1) | N1's absolute bar (the write criterion's under 1 s while a backup runs) becomes a relative bound: the median of the run medians during a backup is at most 2× the median of the alone medians on the same host. | On the reference host the alone median was already above 1 s (1,286 ms), so the absolute bar could not judge a backup's effect; measured 1.06×. | 7 Manual test | Product Manager |
