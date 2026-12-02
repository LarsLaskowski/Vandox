# Plan: Database maintenance and backup

Source: Issue #55 | [spec.md](spec.md)
Tier: security — the change adds a guard that confines where the service writes and deletes files (only inside `backup.directory` and staging files in `storage.directory`, never through a link, only names of its own patterns) and a command that replaces `vandox.db`.
Security areas touched: 9 (file writes: backup files, rotation, `vandoxd compact`), 10 (parsing of external input: the `backup.*` options), 3 (web UI login: a new section of the overview page under `Components/Pages/`), 12 (logging: new log lines), 2 (`deploy/backend/docker-compose.yml`: a volume only, no port binding change), 13 (`.github/scripts/smoke-test-backend.sh`: CI-only test lines, no permission or secret), Docker/CI configuration (`deploy/backend/docker-compose.yml`, `deploy/backend/vandoxd.yaml`, `.github/scripts/smoke-test-backend.sh`)
Plan size: three task groups across Core, Storage, Backend, deployment and a benchmark scenario, with the file-confinement and space rules a security tier must state exactly; past 4,000 words, within twice that.

## Problem / root cause

Feature: see [spec.md](spec.md).

## Verified facts

Probes: Python's SQLite 3.53.1 (the backend bundles e_sqlite3 3.53.4).

| # | Claim | Evidence | Status |
| - | ----- | -------- | ------ |
| 1 | No backup, vacuum or integrity-check code exists; the store never sets `auto_vacuum`. | `grep -rn -i "vacuum\|integrity_check" src`: nothing; `SqliteStore.cs:70-77` | confirmed |
| 2 | `auto_vacuum=INCREMENTAL` after `journal_mode=WAL` on a new file is ignored (WAL writes the header); set first, the mode is 2. | probe; AC6 test repeats it on e_sqlite3 | confirmed |
| 3 | `VACUUM INTO` after a pending `auto_vacuum=INCREMENTAL` writes a copy in mode 2, journal mode `delete`; the target may be a bound parameter. | probe | confirmed |
| 4 | `VACUUM INTO` fails on a `query_only` connection. | probe: `attempt to write a readonly database` | confirmed |
| 5 | `VACUUM INTO` opens its target and `<target>-journal` by name: it follows a link at the target name; given `/proc/self/fd/<n>` it `readlink`s and opens the resulting name (`O_CREAT\|O_NOFOLLOW`, `0644`), so after an unlink it creates `<name> (deleted)` through a planted link, and a link at `<name>-journal` makes it fail. Hence no path SQLite opens lies in `backup.directory` (record 0234). | Security probes `p.py`, `p2.py`–`p5.py` | confirmed |
| 6 | `VACUUM INTO` reads one snapshot while another connection commits. | probe: 154 inserts during a 0.136 s copy, copy passes `integrity_check`; AC1 test | confirmed |
| 7 | `incremental_vacuum(N)` releases one page per step of the statement; Microsoft.Data.Sqlite's `ExecuteNonQuery` steps it to its end, so all `N` pages are released without reading rows. | Python probe: 1 page with one step, 2,048 with all; the AC6 exact-count tests pass on `ExecuteNonQueryAsync` (Dev, G2) | confirmed |
| 8 | Released pages leave the file only at a checkpoint; `wal_checkpoint(TRUNCATE)` returns busy=1 and keeps the `-wal` while a reader holds a snapshot. | probe | confirmed |
| 9 | `locking_mode=EXCLUSIVE` gets `SQLITE_BUSY` at `BEGIN EXCLUSIVE` while another WAL connection is open (idle too) and then keeps others out. | probe; AC7 test | confirmed |
| 10 | The progress handler interrupts `VACUUM INTO` and `integrity_check`. | to verify: AC4 cancel tests (Tester, step 5) | unverified |
| 11 | `VACUUM INTO`, `integrity_check` of the staging copy and `DatabaseCompactor` write no file to SQLite's temp directory (`/tmp`, a `tmpfs` in the container). | Dev, step 3: `strace` of a backup copy, its check and a `compact` with `SQLITE_TMPDIR` on an empty scratch directory: 0 temp files (positive control: 106); result in the area document | confirmed |
| 12 | `struct statx` holds `stx_uid` at offset 20 and `stx_dev_major`/`stx_dev_minor` at 136/140; bind mounts of one file system share the device. `DriveInfo(path).TotalSize` is the `statfs` size of the file system holding `path`. | to verify: `FileProbeTests` (Core) and `FreeSpaceTests` (Backend), Tester, steps 2 and 5; Linux uapi header, from memory | unverified |
| 13 | `SQLITE_FULL` reaches the caller of `VACUUM INTO` on a full target volume. | to verify: no test can fill a volume; the scripted store tests the mapping (if wrong, the cause is `DatabaseError`) | unverified |
| 14 | Incremental mode costs little on the write path (dev host, decided in *Benchmark*); the write criterion holds while a backup runs (N1). | PM, the write scenario during a real backup on the NAS (*Benchmark*: procedure, the PM's 2× pass condition): median 1.06× alone, N1 met; `--backup` there (dry run): 1.20× during a copy, a backup's effect only | confirmed |
| 15 | Busy is `SqliteErrorCode` 5; free space is `DriveInfo(path).AvailableFreeSpace`. | `RetentionService.IsBusy`; `Ingest/FreeSpace.cs` | confirmed |
| 16 | The PM's container matches the `docker run` command of `docs/INSTALL.md` step 4: a host directory at `/data` and `--user` set to a host user's ids, not the image's user. | dry run: container user; the restore block ran on the host data directory; spec N7 | confirmed |
| 17 | Every guide block (restore, mount, compact) works as written on the NAS; the compose variant is not dry-run. | dry run (`docker run` variant): mount, compact, restore, (c) and (d) passed; text fixes in *Dry run* | confirmed |
| 18 | Record 0212 is unreleased. | `git tag --contains` of its commit: empty | confirmed |
| 19 | The example `vandoxd.yaml` sets every key but two; the key order is asserted. | `BackendConfigLoaderTests.cs:53,803` | confirmed |
| 20 | On Synology, each shared folder is a btrfs subvolume with its own `st_dev`; `statfs` reports the whole volume, so total sizes are equal. | dry run: event 88 `same_volume=true` with `/data` and `/backups` on one volume | confirmed |
| 21 | `VACUUM INTO` after `auto_vacuum=INCREMENTAL` adds pointer-map pages (7 pages on a 20,533,248-byte file); `incremental_vacuum` plus `TRUNCATE` shrinks the file by more than the released pages (2,051 for 2,048). | Devil's Advocate probes | confirmed |
| 22 | A progress handler at 1,000 instructions fires during `VACUUM INTO` only when one table's copy runs past 1,000 instructions (3 rows: never; 500 rows: after the snapshot). | Devil's Advocate probe | confirmed |
| 23 | `PRAGMA integrity_check` on a `Mode=ReadOnly` connection skips CHECK constraints; on a `ReadWrite` connection with `PRAGMA query_only=1` it checks them and still cannot write. | Dev measurement, step 3 | confirmed |
| 24 | Microsoft.Data.Sqlite's async methods run synchronously: `VACUUM INTO` of 1 GiB blocked the caller about 27 s. | Dev measurement, step 3 | confirmed |
| 25 | On Linux, .NET raises a write to a full volume as an `IOException` whose `HResult` is the errno (28 `ENOSPC`; 122 `EDQUOT`), so the byte copy into a full backup volume is recognizable. | Tester, mode `coverage`: the `/dev/full` probe (log, G2) | confirmed |
| 26 | On the NAS's shared folder with ACLs a backup created `0600` shows mode `777`; its inherited ACL (administrators and the container's user, `rwx`) decides access, not the mode. | dry run: `stat`, `synoacltool -get` | confirmed |

## Tests per criterion

| AC | Test(s) | Test file |
| -- | ------- | --------- |
| AC1 | `SqliteStoreCopyToWritesCheckedCopyWhileBatchesCommit` (a store with enough rows that one table's copy runs past 1,000 instructions, fact 22; asserts `CopyStepTaken` fired; a batch committed from it is acknowledged and absent from the copy; the target's bytes pass the check; staging file gone); `SqliteStoreCopyToWritesOnlyIntoTargetWhenNameIsSwapped` (Linux: from `CopyStepTaken` the test unlinks the temporary name and plants links at `<temp>`, `<temp> (deleted)` and `<temp>-journal` to an outside folder; afterwards the outside folder is empty, the share holds only the links, no `0644` file exists in share, outside folder or storage directory, the target's bytes pass the check); `BackupRunnerWritesDueBackupUnderItsName` (mode `0600`); `BackupRunnerRefusesSwappedTemporaryName` (`InTheWay`, no final name); `BackupRunnerIsDueAfterIntervalAndNotBefore`; `BackupFolderNamesParseAndFormat`; `FileProbeCreateExclusiveCreatesPrivateFileAndRefusesEntries` (review round 1, Core: new file mode `0600` on Linux; a regular file, a directory, a link to a missing target and a link to an outside file at the name → `IOException`, the link's target untouched); N1: fact 14; CI: smoke test finds `backups/vandox-*.db`, mode `0600` | `SqliteStoreMaintenanceTests.cs` (Storage); `BackupRunnerTests.cs`, `BackupFolderTests.cs` (Backend); `FileProbeTests.cs` (Core); smoke test |
| AC2 | `SqliteStoreRestoredCopyOpensWithItsDataAndOpensSequenceGap` (seq 15 after 1–10 → gap 11–14); `SqliteStoreRestoredOlderCopyMigrates` (`RetentionSamples.UndoStepEighteen` on the copy and `schema_version` set to 17 in `meta`, as `SqliteStoreOpenTests.cs:175`) | `SqliteStoreMaintenanceTests.cs` |
| AC3 | `BackupFolderRotateKeepsNewestAndTouchesNoOtherFile` (other names, links and directories with backup names untouched); `BackupRunnerRotatesOnlyAfterPassedCheck` | `BackupFolderTests.cs`, `BackupRunnerTests.cs` |
| AC4 | `BackupRunnerMapsEachFailureToItsCause` (DataRow per cause); `BackupRunnerRetriesAfterOneHourWithinRun`; `BackupFolderRemovesStaleTemporaryFilesNotLinks`; `SqliteStoreCopyToRemovesStagingFile` (after a pass, a failed check and a cancel from `CopyStepTaken`; a stale regular staging file and its `-journal` removed; a link at the staging name neither followed nor removed, `StoreException`); `SqliteStoreRemoveStaleStagingRemovesRegularFilesNotLinks` (no copy running; same cases); `BackupRunnerRemovesStaleStagingBeforeSpaceCheck` (the scripted store records the call order: `RemoveStaleStaging` before `GetDatabaseBytes`); review round 1: `SqliteStoreCopyToPassesFullTargetErrorUnwrapped` (Linux; target `/dev/full` opened as `FileStream` for writing; if the store's position reset rejects it, a test-local `FileStream` subclass over a share file whose `WriteAsync(ReadOnlyMemory<byte>, CancellationToken)` throws `IOException("No space left on device", 28)`: `ThrowsExactly<IOException>` with `HResult` 28, no `StoreException`, staging file and `-journal` gone), `SqliteStoreCopyToFailsWhenTargetLengthDiffers` adapted (`ThrowsExactly<IOException>`, message starts `the copy is 4194304 bytes, the staging file `, staging gone) | `BackupRunnerTests.cs`, `BackupFolderTests.cs`, `SqliteStoreMaintenanceTests.cs` |
| AC5 | `BackendConfigLoaderReadsBackupOptions`; `BackendConfigLoaderRefusesBackupOptions`; `BackupConfigParsesKeep`; `BackupSettingsFromConfigIsNullWithoutDirectory`; `MaintenanceServiceLogsBackupsOffAndOn`; adapted `BackendConfigKeysListErrorLogPathsBeforeTimeZone` and the example test; CI: smoke test | `BackendConfigLoaderTests.cs`, `BackupConfigTests.cs` (Core); `BackupSettingsTests.cs`, `MaintenanceServiceTests.cs` (Backend) |
| AC6 | `SqliteStoreOpenCreatesDatabaseInIncrementalVacuumMode`; `SqliteStoreVacuumStepReleasesPagesAndCheckpointTruncates` (`freelist_count` before − after equals the released count, released = min(free, pages); file shorter by at least released × page size, fact 21; `-wal` 0 bytes); `SqliteStoreCheckpointReportsBusyWithoutWaitingForReader`; `VacuumRunnerStepsBoundedAndCheckpointsAfterPass`; `VacuumRunnerRetriesPendingCheckpointBeforeSteps`; `VacuumRunnerStopsPassWhenBusy` | `SqliteStoreOpenTests.cs`, `SqliteStoreMaintenanceTests.cs` (Storage); `VacuumRunnerTests.cs` |
| AC7 | `DatabaseCompactorConvertsAndShrinksLegacyDatabase` (legacy file: WAL set before the store opens it; after: mode 2, same records, no staging file, `0600`); `DatabaseCompactorLeavesIncrementalDatabaseUnchanged`; `DatabaseCompactorRefusesWhileStoreIsOpen` (busy, unchanged); `DatabaseCompactorRefusesBelowNeededSpace` (need of `NeededBytes`: need − 1 and unknown refused, need compacts; a DataRow with a stale regular `vandox.db.compact` and `-journal` present compacts at the need, the stale files gone); `DatabaseCompactorNeededBytesCountsPointerMapPages` (DataRows incl. 20,533,248 bytes at 4,096 → at least 7 pages more); `DatabaseCompactorRefusesOtherOwner` (`ownedByProcess` false → `WrongOwner`, nothing written); `DatabaseCompactorCheckpointCompletedOnlyWithEmptyWal` (DataRows: busy 0 and `-wal` absent or 0 → true; busy 1 or `-wal` > 0 → false); `DatabaseCompactorRefusesLinks`; `VacuumRunnerWarnsWhenNotIncremental`; `CompactCommandPrintsSizesAndExitCodes` (each outcome's text); `CompactCommandReportsEachRefusal`; `CommandLineParsesCompact`; CI: smoke test runs `compact` in the container | `DatabaseCompactorTests.cs` (Storage); `VacuumRunnerTests.cs`, `CompactCommandTests.cs`, `CommandLineTests.cs` |
| AC8 | `OverviewBackupViewDescribesEachState` (DataRow per state of AC8); `OverviewPageShowsBackupSection` | `OverviewBackupViewTests.cs`, `OverviewPageTests.cs` |
| AC9 | manual: the Product Manager's dry run on the Synology NAS with the image built from the stamped head (below) | — |
| AC10 | `BackupRunnerLogsWrittenRotatedFailedAndFuture`; `BackupRunnerLogsFailureWithCauseAndError` (review round 1: rows `check-failed` → `backup failed CheckFailed the integrity check failed: the database may be damaged`, `no-space` → `backup failed NotEnoughSpace not enough free space for a backup`, new `directory-at-final` → `backup failed InTheWay a link or another entry is in the way of a backup file`, new `interrupted` → `backup failed Interrupted interrupted by the service's stop`; `database-error` unchanged); `VacuumRunnerWarnsWhenNotIncremental` (AC7, adapted: `vacuum mode not incremental space is not returned to the volume until vandoxd compact has run with the service stopped`, and the `Remedy` attribute equals `VacuumRunner.CompactRemedy`); `VacuumRunnerLogsReleasedBytes`; `CompactCommandLogsFailures`; `FileProbeGetDeviceComparesFileSystems`; `FileProbeGetOwnerIsEffectiveUser` (Linux); `FreeSpaceTotalProbeReadsVolumeSize` | `BackupRunnerTests.cs`, `VacuumRunnerTests.cs`, `CompactCommandTests.cs`, `FreeSpaceTests.cs` (Backend); `FileProbeTests.cs` (Core) |
| AC11 | `BackupRunnerRefusesShortSpace` (DataRows: same device; different device and total size; different device, same total size → one file system; unknown device or total → one; unknown free space; on each file system one byte short refused, exact accepted; `SameVolume` of event 88 per row); `BackupFolderScanIgnoresFutureNames` and `BackupRunnerWarnsAboutFutureName` | `BackupRunnerTests.cs`, `BackupFolderTests.cs` |

**Shell procedures** (`docs/INSTALL.md`: restore, mount, compact): each block is one `&&` chain whose first link checks its
variables (`test -f "$BACKUP"`, `test -d "$DATA"`, `test -n "$VANDOX_USER"`). (a) All lines at once and (b) one at a time behave alike;
(c) a failing link stops the chain, and every prefix leaves a state the block runs again from (at worst a stopped container);
(d) a lost variable fails the first link before anything changes. Held by the dry run only (the PM runs (c) and (d) once each); the
smoke test lines are CI-only.

## Approach

**Storage (`src/Vandox.Storage`).**
- `WriterPragmas` starts with `PRAGMA auto_vacuum=INCREMENTAL;` before the WAL pragma: effective only for a file without content.
- `DatabaseCopy.WriteAsync` (shared by the backup and `compact`) writes a staging file in the storage directory only, the one
  directory SQLite ever opens a path in (record 0234): `DatabaseCopy.RemoveStaging` (the one helper every staging removal uses)
  deletes a stale regular staging file and its `-journal` (any other entry → `IOException`, never followed); create the staging file with `FileProbe.CreateExclusive` and close it;
  `VACUUM INTO $path`; `CheckAsync` opens a `ReadWrite` connection to it and runs `PRAGMA query_only=1` (a `ReadOnly` connection skips CHECK constraints, fact 23), attaches the progress handler and runs `PRAGMA
  integrity_check(1)` (passed when the one row is `ok`). On a failed check or any exception it calls `RemoveStaging`, then returns `CheckFailed` or rethrows. `firstStep` is called once from the source's progress
  handler (test hook).
- `SqliteStore.CopyToAsync(target)` starts with `await Task.Yield()` (fact 24: the copy would otherwise block the caller, host start-up
  included; nothing else may rely on it), then opens its own connection (`ReadWrite`, pooling off, busy timeout 5 s, not `query_only`),
  attaches the progress handler at `ReaderQuery.ProgressInstructions` (1,000, never smaller) with `CopyStepTaken` as first step, and
  calls `DatabaseCopy.WriteAsync` with `<storage>/vandox.db.backup` (the copy keeps the source's `auto_vacuum` mode; only `compact` converts). On `Passed` it opens the staging file with
  `FileProbe.OpenRegular` (no follow), copies it into `target` from position 0 in 1 MiB blocks (memory independent of the size, N2;
  cancellable between blocks), and compares the lengths (`IOException` when they differ). The staging
  file and its `-journal` are deleted in `finally` (`RemoveStaging`). `RemoveStaleStaging()` calls `RemoveStaging` on
  `<storage>/vandox.db.backup` alone, so a leftover of a crash never counts against the space check (E13). SQLite errors and I/O
  errors on the staging side only — `VACUUM INTO` and the check, opening, reading and removing the staging file, `RemoveStaleStaging`
  — become `StoreException` ("store: backup: …"; the runner's `DatabaseError`), cancellation through `ReaderQuery.Translate`. Errors
  of the target (setting its position, writing, flushing, the length mismatch) propagate unwrapped, so `BackupRunner.Classify`
  maps `ENOSPC`/`EDQUOT` to `VolumeFull` and any other to `WriteError` (review round 1: the block loop reads the staging file inside
  the wrapping and writes the target outside it). It holds no reader slot and not the writer lock.
- `VacuumStepAsync(pages)` runs `PRAGMA incremental_vacuum($pages)` under the writer lock in one immediate transaction (as
  `RunRetentionAsync`) with `ExecuteNonQueryAsync` (fact 7), and returns `freelist_count` before minus after. `pages` is 1 to `MaxVacuumStepPages`.
- `CheckpointAsync` under the writer lock: `PRAGMA busy_timeout=0`, `PRAGMA wal_checkpoint(TRUNCATE)`, `PRAGMA busy_timeout=5000`
  (restored in `finally`); `true` when the first column is 0. It never waits for a reader.
- `VacuumStateAsync` reads `auto_vacuum`, `page_size`, `freelist_count` on a reader.
- `DatabaseCompactor.CompactAsync`: `DatabaseFile.RequireExisting` (regular `vandox.db`, `-wal`/`-shm` regular if present);
  `ownedByProcess(vandox.db)` `false` → `WrongOwner` before anything is written (`null`, unknown off Linux, passes); open a
  connection (busy timeout 2 s) with `locking_mode=EXCLUSIVE` and `BEGIN EXCLUSIVE; COMMIT` (busy → `StoreException` with `IsBusy`); then
  `RemoveStaging(vandox.db.compact)` before any size is read; mode 2 →
  `AlreadyIncremental`; `BytesBefore` = `vandox.db` + `-wal`; `BytesNeeded` = `NeededBytes(BytesBefore, page_size)` =
  `BytesBefore + page_size × (⌈(BytesBefore / page_size) / (page_size / 5)⌉ + 1)` (pointer-map pages, fact 21; the formula goes into
  the area document); free space below it or unknown → `NotEnoughSpace`; `wal_checkpoint(TRUNCATE)`, then
  `CheckpointCompleted(column 0, length of -wal or null)` (`true` only for 0 and an absent or empty `-wal`), else `WalNotEmpty`;
  `PRAGMA auto_vacuum=INCREMENTAL`; `DatabaseCopy.WriteAsync` to `vandox.db.compact`; on `Passed` `CheckpointCompleted` again, then
  `File.Move(staging, vandox.db, overwrite: true)` while the lock is held, then close. Every refusal leaves `vandox.db` unchanged.
- `StoreException.IsBusy` (inner `SqliteException` code 5) and `IsFull` (13); `RetentionService` uses `IsBusy` instead of its private copy.

**Core.** `BackupConfig` and its validation in `BackendConfigLoader` (keys after `storage.directory`); `FileProbe.GetDevice`,
`GetOwner` (`stx_uid`, not followed) and `GetEffectiveUserId` (`geteuid` through `LibraryImport`, as `Statx`; `null` off Linux);
`FileProbe.CreateExclusive` (`FileMode.CreateNew`, `FileAccess.Write`, `FileShare.None`, `UnixCreateMode` `0600` on Linux and macOS;
`O_EXCL` follows no link) is the one exclusive create of `BackupFolder.CreateTemporary`, `DatabaseCopy` and `DatabaseFile`
(review round 1).
Error texts (`config: <file>:<line>: <key>: <reason>`):
- `backup.directory`: `must be an absolute, clean path (no trailing slash, no . or .. elements)`; equal to or inside
  `storage.directory` (textual, after the clean-path rule): `must not be storage.directory or a directory inside it`.
- `backup.interval`: `must be a whole number of minutes or hours from 1h to 168h, such as 24h or 12h` (`ConfigDuration`).
- `backup.keep`: `must be a whole number from 1 to 100, such as 7` (1 to 3 ASCII digits, no leading zero).

**Backend (`src/Vandox.Backend/Maintenance/`).**
- `MaintenanceService` (hosted, beside retention): at start logs event 87 when backups are off (`BackupRunner` logs 88 on its first call), then `VacuumRunner.CheckModeAsync` (event 93 once
  when the mode is not 2); then at start and every 5 minutes (`PeriodicTimer` on the injected clock) `BackupRunner.RunIfDueAsync`,
  then `VacuumRunner.RunAsync` — in turn, never at once.
- `BackupRunner.RunIfDueAsync`: scan; `BackupStatus.Scanned`; due when the newest backup (name time at most now + 5 minutes) is older
  than `Interval` or absent, and no failure of this run lies within the last hour. Then: remove stale temporaries (regular files
  only) and `store.RemoveStaleStaging()`, both before the space check; space (E12) with `D` = `GetDatabaseBytes()`: the two directories are one file system unless `Device` of both is known and
  differs **and** `TotalSize` of both is known and differs (fact 20; event 88 `SameVolume` logs this result); one file system: free
  space of `storage.directory` at least `2 × D + MinFreeBytes`; two: storage at least `D + MinFreeBytes` and backup at least `D`;
  a needed free space unknown or short → `NotEnoughSpace`; stamp = now truncated to the second (UTC); final name taken (any entry) →
  `InTheWay`; `BackupFolder.CreateTemporary` (an entry at the name → `InTheWay`); `CopyToAsync(stream)`; `Passed` →
  `Flush(flushToDisk: true)`, `FileProbe.IsSameFile(temp, handle)` (else `InTheWay`), close, `File.Move(temp, final, overwrite:
  false)`, event 89, `Written`, rotation (event 91 when it deleted any). On any failure the temporary name is deleted only while
  `IsSameFile` holds. Cause mapping: `DirectoryNotFoundException` or scan of a non-directory → `DirectoryMissing`;
  `UnauthorizedAccessException` → `DirectoryNotWritable`; `IOException` with an entry at the temporary or final name → `InTheWay`,
  other `IOException` → `WriteError`; `StoreException.IsFull` → `VolumeFull`, other `StoreException` → `DatabaseError`;
  `CheckFailed` → `CheckFailed` (also `CheckFailedAt`); cancellation while stopping → `Interrupted`. Each failure: event 90,
  `Status.Failed`. Each future name: event 92.
- Settled in G2 (Lead, mode `decide`): every tick scans (so `Scanned` stays current) and only then applies the hour after a failure;
  a scan failure is a failed attempt, not logged again within that hour. An `IOException` with `HResult` 28 or 122 (fact 25) →
  `VolumeFull`. A failed rescan or rotation after the rename leaves the backup written (event 89 stays) and is a failed attempt
  with cause `DirectoryNotWritable` and the exception's message (event 90), caught in `Finish` itself, never through `Classify`
  (whose final-name rule would say `InTheWay`). A temporary file whose delete fails stays for the next attempt (E13): the
  attempt's failure is already logged, and a rethrow from `finally` would replace its cause.
- `BackupFolder`: name `vandox-yyyyMMddTHHmmssZ.db` (regex `^vandox-[0-9]{8}T[0-9]{6}Z\.db$`, parsed exactly, invariant culture),
  temporary `<name>.tmp` (created by `CreateTemporary` through `FileProbe.CreateExclusive`), stale pattern `^vandox-[0-9]{8}T[0-9]{6}Z\.db\.tmp$` (no SQLite file is ever made there). Scan reads names in the one directory
  (no recursion), keeps only regular files (no follow) for backups and stale files; rotation deletes the oldest regular backups
  beyond `Keep` among those not in the future, re-checking each is regular right before `File.Delete`.
- Overview layout (after *Incidents*): `<h2>Backup</h2>`; off: one `<p>` with the off text. Otherwise `<dl>`: `<dt>Last backup</dt>`
  with the text and, when overdue, `" "` + `<span class="stale">overdue</span>`; `<dt>Integrity check</dt>` with its text; then, only
  with a failed attempt, `<p class="failure">Last attempt failed at <time>: <reason></p>`. Texts as spec S10; times
  `LogsView.ShowSeconds`, ages `OverviewText.Age`, sizes `OverviewText.Size`. The page reads `BackupStatus.Current` (memory only) into
  `OverviewData.Backup`; no store call is added.
- `VacuumRunner.RunAsync`: state; mode not 2 → nothing; checkpoint pending → `CheckpointAsync` first, still busy → end; when
  `FreePages × PageSize` is at least 16 MiB: up to 16 steps of `min(FreePages, 2048)` pages while pages remain, then
  `CheckpointAsync` (pending when `false`); event 94 with released × page size when above 0. Busy → event 95, other
  `StoreException` → event 96; both end the pass.
- `vandoxd compact`: `CommandLine` (name, usage line `{BinaryName} [flags] compact [-config file]` / `rewrite the database in
  incremental vacuum mode; run it with the service stopped`), `CompactCommand` over `StoreCommand.RunConfiguredAsync` (extracted from
  `StoreCommand.RunAsync`, which then calls it); it passes `ownedByProcess` = `GetOwner(path) == GetEffectiveUserId()` when both are
  known, else `null`. Stdout `Size before:         <n> bytes\nSize after:          <n> bytes\n` or `The
  database is already in incremental vacuum mode; nothing to do.\n`, exit 0. Failures exit 1 with event 97 `{Error}` (busy: `the
  database is in use; stop the service first`; check failed: `the integrity check of the compacted copy failed; the database is
  unchanged`; `WrongOwner`: `vandox.db belongs to another user; run compact as the container's user`; `WalNotEmpty`: `the
  write-ahead log could not be emptied; the database is unchanged`; other: the store's message), event 98 for space, event 99 when
  interrupted.

Log lines (`BackendLog`, logger `maintenance`; compact: `vandoxd`): 87 information `backups off`; 88 information `backups on
{Directory} {Interval} {Keep} {SameVolume}`; 89 information `backup written {File} {Bytes} {Seconds}`; 90 error `backup failed {Cause}
{Error}` (`{Error}` is the exception's message; a failure without an exception — `CheckFailed`, `NotEnoughSpace`, `InTheWay`
without one, `Interrupted` — logs `BackupCauseText.Of(cause)` instead, so E4's line says the database may be damaged; review round
1); 91 information `backups rotated {Deleted}`; 92 warning `backup named in the future {File}`; 93 warning `vacuum mode not
incremental {Remedy}` (`Remedy` is `VacuumRunner.CompactRemedy`: `space is not returned to the volume until vandoxd compact has run
with the service stopped`, S7; review round 1); 94 information `vacuum released {Bytes}`; 95 warning `vacuum step
busy`; 96 error `vacuum step failed {Error}`; 97 error `compact failed {Error}`; 98 error `compact needs space {Needed} {Available}`
(`{Available}` -1 when unknown); 99 warning `compact interrupted`.

Cause texts (`BackupCauseText.Of`): `the backup directory is missing or not a directory`; `the backup directory is not writable`; `not
enough free space for a backup`; `the backup volume ran full`; `the integrity check failed: the database may be damaged`; `a link or
another entry is in the way of a backup file`; `interrupted by the service's stop`; `the database could not be read`; `the backup file
could not be written`.

**Deployment.** Compose file: `- ./backups:/backups` with a comment (create `backups/` owned by the container's user). Example
`vandoxd.yaml`: section `backup` with `directory: /backups`, `interval: 24h`, `keep: 7` and comments. Smoke test: `mkdir backups`,
`sudo chown 65532:65532`, wait up to 60 s after healthy for one `backups/vandox-*.db` (mode `0600`), and after the clean stop run
`docker compose run --rm vandoxd compact`, expecting exit 0 and the "already in incremental vacuum mode" line.

**Benchmark (fact 14, N1).** `tools/Vandox.StorageBenchmark --backup [--size N]`: builds a store of about 1 GB, then reports the
median of five batches alone and while `CopyToAsync` runs beside it, their ratio and each stage's seconds. Its batches write into a
1 GB store, so its times are not the write criterion's (a fresh store; dev host: about 2.5 times as long): it shows the backup's own
effect. Dev host (Lead, after step 3): storage benchmark 377 ms before, 391.5 ms after the `auto_vacuum` pragma (+3.1 % mean, +3.8 %
median of medians, spread ±15 %), accepted as noise; `--backup`: alone 856–1,030 ms, during a copy 893 ms, copy and check 29.6 s.
Reference host (PM, dry run, self-contained build of `75d6ee8`, the data volume, the `vandoxd` container running): alone 3,874, 3,975,
3,875, 3,788, 4,040 ms (median 3,875); during a copy 24 batches, median 4,638 ms (1.20×), slowest 6,544 ms, all in the `VACUUM INTO`
and check stage (110.1 s); byte copy 2.8 s (888 MiB), no batch in it.

Decided after the dry run (Lead, mode `decide`): N1 stays as worded. Holding `--backup` to 1 s was a plan defect (its baseline was
near 1 s already on the dev host); the tool's verdict line goes, its ratio stays. N1 is measured as worded: the write scenario of
*Storage write throughput* on the volume of `data/` while the backend makes a real backup. Not taken then: a bound relative to the alone
median (a weaker N1: the PM's to decide, and only if the run is void — it was, and the PM took it, below); pacing now (1.20× on the 906–936 ms of the
write scenario projects to 1.09–1.12 s, but across two scenarios: measured first); a rerun with the container stopped (the real
backup needs it running; the alone runs of the same session are the baseline).

Procedure (PM, self-contained build of the head, `BENCH` an empty folder on the volume of `data/` and `backups/`): (1) container
running, no backup: `publish-sc/Vandox.StorageBenchmark "$BENCH"` three times; (2) move the backups out of `backups/` (or delete the
dry-run backup if the volume lacks `2 × D + ingest.min_free` beside it), `START=$(date -u +%Y-%m-%dT%H:%M:%SZ)`, `sudo docker restart
vandoxd` (the first tick makes the backup); (3) at once `until sudo docker logs --since "$START" vandoxd 2>&1 | grep -q 'backup
written'; do date -u +%T; publish-sc/Vandox.StorageBenchmark "$BENCH"; done`; (4) report the volume (SSD or HDD), every run's median
with its start time, the time and seconds of event 89, then put the backups back. Runs ending before event 89 count; at least five.

Pass condition (Product Manager, 2026-12-02, replacing the 1 s bar above, which declared a run void when the alone median was already
at or above 1 s): the median of the counted medians is at most **2×** the median of the alone medians on the same host and volume → N1
met. Above 2× → fallback: pace both stages (a pause after each 1 MiB block, one in the progress handler; longer snapshot, `-wal`
growth), Dev, record 0234 updated, new image, the procedure again. The write criterion of *Storage write throughput* itself (under 1 s
alone) is unchanged; N1 bounds only a backup's added cost. Result (reference host, SSD data volume): alone 1,286, 1,349, 1,255 ms
(median 1,286 ms); during the backup 84 counted runs, median 1,363 ms (1.06×), slowest 2,038 ms → **N1 met**, no pacing.

**Dry run (AC9, Product Manager, before step 8).** The orchestrator hands over `vandox:pr` built from the stamped head as a
`docker save` tar (*An artifact the Product Manager cannot build*). Checklist: the container's data mount and user (fact 16); re-create
it with `/backups` per the guide; event 88 `SameVolume` = `true` with both folders on one volume (pass condition, fact 20); a backup on
disk and on the overview; `stat -c '%a %u:%g' <backups>/vandox-*.db` and `synoacltool -get <one backup>`, output recorded; a restore
per the guide with its data and gap; `compact` per the upgrade notes; (c) and (d) once each; the self-contained `--backup` benchmark
on the data volume (fact 14), result in `docs/BENCHMARKS.md`. A deviation is fixed in the guide before step 8.
Results (2026-12-02, `vandox:pr` of `75d6ee8` and later): **AC9 pass**. Facts 16, 17, 20 and 26; `compact` 14,159,310,848 →
13,764,177,920 bytes; events `backups off` (no `backup:` section) and `backups on … same_volume=true`; `backup written`, 13,764,227,072
bytes in 771.9 s (about 56 s/GB) while the service kept ingesting, on the overview's Backup section (12.8 GiB, check passed); the
restored database opened with its data and the `sequence_missing` gap (Gaps: the interval, *Final*, *Records did not arrive*); (c), the
restore into an empty data folder, and (d), the failing paths, behaved as designed; N1 met (1.06×, *Benchmark*). Guide fixes (Dev, `docs/INSTALL.md`; no block
changes, so no second dry run): `VANDOX_USER` of an existing container from `sudo docker inspect vandoxd --format '{{.Config.User}}'`
(empty: the image's `65532:65532`), not an example ID; another image name (a test build) replaces `networlddev/vandox:"$TAG"`; on a
Synology shared folder with ACLs the files show `777` and the inherited ACL decides (`synoacltool -get`): narrowing needed only when
it lists anyone beyond the container's user and administrators; the upgrade notes add the example's `backup:` section (a file
without it keeps backups off); the gap appears in the History view as *Records did not arrive*;
the name time and the overview's age count from the start of the copy, so a large backup appears minutes old; duration about 56 s
per GB on the NAS. AC9 unchanged.

Early draft PR: yes

## Options considered

- Backup method (OQ4) and where SQLite writes: online backup API, file copy after a checkpoint, `VACUUM INTO` by path or through
  `/proc/self/fd` in the backup folder, a private `0700` subfolder of it, a staging file in the storage directory copied through a
  handle (chosen) — record 0234.
- Conversion and vacuum: at start-up (PM), in-place `VACUUM` (copy in `/tmp`, RAM), `VACUUM INTO` plus rename (chosen);
  `auto_vacuum=FULL` against bounded steps (chosen) — record 0235.
- Same file system: mount points (each bind mount is one); the `statx` device alone (fails open on btrfs subvolumes); always one file
  system (refuses a separate backup disk short of `2 × D + MinFreeBytes` that needs only `D`); device and `statfs` size both
  different (chosen, fails safe).
- `compact`'s need: one file size (too small, fact 21) against the pointer-map formula (chosen).
- Overview source: a directory listing per refresh of every open page against the service's status of the last tick (chosen).
- Checkpoint: with the 5 s busy timeout (ingest waits behind a reader) against no wait and a retry (chosen).

## Affected projects and types

| Project | Type / file | Change |
| ------- | ----------- | ------ |
| Vandox.Core | `Configuration/BackupConfig.cs` (new), `BackendConfig.cs`, `BackendConfigLoader.cs`, `IO/FileProbe.cs` | options, validation, device, owner and user probes |
| Vandox.Storage | `IMaintenanceStore.cs`, `BackupCopyOutcome.cs`, `VacuumState.cs`, `DatabaseCopy.cs`, `DatabaseCompactor.cs`, `CompactResult.cs`, `CompactOutcome.cs` (new); `SqliteStore.cs`, `StoreException.cs`, `StorageLimits.cs`, `DatabaseFile.cs` | copy, check, vacuum, compact |
| Vandox.Backend | `Maintenance/` (new: `MaintenanceService`, `BackupRunner`, `VacuumRunner`, `BackupFolder`, `BackupScan`, `BackupFile`, `BackupSettings`, `BackupProbes`, `BackupStatus`, `BackupSnapshot`, `BackupCause`, `BackupCauseText`); `Overview/OverviewBackupView.cs`, `OverviewBackup.cs` (new), `OverviewModel.cs`, `OverviewData.cs`, `OverviewView.cs`; `Components/Pages/OverviewPage.razor(.cs)`; `Cli/CompactCommand.cs` (new), `StoreCommand.cs`, `CommandLine.cs`, `CommandOptions.cs`; `Hosting/BackendApp.cs`, `ServeCommand.cs`, `BackendLog.cs`; `Ingest/FreeSpace.cs`; `Retention/RetentionService.cs` | service, page, command |
| deploy, CI | `deploy/backend/docker-compose.yml`, `deploy/backend/vandoxd.yaml`, `.github/scripts/smoke-test-backend.sh` | mount, example, smoke test |
| tools | `Vandox.StorageBenchmark/BackupBenchmark.cs` (new), `Program.cs` | `--backup` scenario |

## Signatures (for the Dev's skeleton)

Vandox.Core:
- `public sealed class BackupConfig` — `[ConfigKey("directory")] public string? Directory { get; set; }`, `[ConfigKey("interval")] public string Interval { get; set; } = "24h";`, `[ConfigKey("keep")] public string Keep { get; set; } = "7";`, `public TimeSpan GetInterval()`, `public int GetKeep()`, `public static bool TryParseKeep(string text, out int keep)`, `public static bool TryParseInterval(string text, out TimeSpan interval)` (1h–168h, up to 5 digits, so 10080m is valid)
- `ConfigDuration`: `public static bool TryParse(string text, int maxDigits, out TimeSpan value)` (the existing overload delegates with its default of 4 digits)
- `BackendConfig`: `[ConfigKey("backup")] public BackupConfig Backup { get; } = new();`
- `FileProbe`: `public static long? GetDevice(string path)`, `public static long? GetOwner(string path)`, `public static long? GetEffectiveUserId()`, `public static bool IsSameFile(string path, SafeFileHandle handle)` (regular, not followed, same device and inode; off Linux only the regular-file check), `public static FileStream CreateExclusive(string path)` (review round 1; an I/O error when any entry, a link included, is at the name)

Vandox.Storage:
- `public interface IMaintenanceStore` — `long GetDatabaseBytes();`, `Task<BackupCopyOutcome> CopyToAsync(FileStream target, CancellationToken cancellationToken);`, `Task<VacuumState> VacuumStateAsync(CancellationToken cancellationToken);`, `Task<long> VacuumStepAsync(int pages, CancellationToken cancellationToken);`, `Task<bool> CheckpointAsync(CancellationToken cancellationToken);`, `void RemoveStaleStaging();` (implemented by `SqliteStore`)
- `public enum BackupCopyOutcome { Passed, CheckFailed }`
- `public sealed class VacuumState` — `public bool Incremental { get; init; }`, `public long PageSize { get; init; }`, `public long FreePages { get; init; }`
- `SqliteStore`: `internal Action? CopyStepTaken { get; set; }`
- `internal static class DatabaseCopy` — `internal static Task<BackupCopyOutcome> WriteAsync(SqliteConnection source, string stagingPath, Action? firstStep, CancellationToken cancellationToken)`, `internal static Task<bool> CheckAsync(string databasePath, CancellationToken cancellationToken)` (read-write with query_only, fact 23), `internal static void RemoveStaging(string stagingPath)`
- `public static class DatabaseCompactor` — `public static Task<CompactResult> CompactAsync(string directory, Func<string, long?> freeSpace, Func<string, bool?> ownedByProcess, CancellationToken cancellationToken)`, `internal static long NeededBytes(long bytesBefore, long pageSize)`, `internal static bool CheckpointCompleted(long busy, long? walBytes)`
- `public sealed class CompactResult` — `public CompactOutcome Outcome { get; init; }`, `public long BytesBefore { get; init; }`, `public long BytesAfter { get; init; }`, `public long BytesNeeded { get; init; }`, `public long? BytesAvailable { get; init; }`
- `public enum CompactOutcome { Compacted, AlreadyIncremental, NotEnoughSpace, CheckFailed, WrongOwner, WalNotEmpty }`
- `StoreException`: `public bool IsBusy { get; }`, `public bool IsFull { get; }`
- `StorageLimits`: `public const int MaxVacuumStepPages = 2048;`
- `DatabaseFile`: `internal static void RequireExisting(string path)`

Vandox.Backend (`Vandox.Backend.Maintenance` unless named):
- `public sealed class BackupSettings` — `public string Directory { get; init; } = string.Empty;`, `public string StorageDirectory { get; init; } = string.Empty;`, `public TimeSpan Interval { get; init; }`, `public int Keep { get; init; }`, `public long MinFreeBytes { get; init; }`, `public static BackupSettings? FromConfig(BackendConfig config)`
- `public sealed class BackupFile` — `public string Name { get; init; } = string.Empty;`, `public DateTimeOffset CreatedAt { get; init; }`, `public long Bytes { get; init; }`
- `public sealed class BackupScan` — `public IReadOnlyList<BackupFile> Backups { get; init; } = [];`, `public IReadOnlyList<string> Future { get; init; } = [];`, `public IReadOnlyList<string> Stale { get; init; } = [];`, `public BackupFile? Newest { get; }`
- `internal static class BackupFolder` — `internal static BackupScan Scan(string directory, DateTimeOffset now)`, `internal static string FileName(DateTimeOffset createdAt)`, `internal static string TemporaryName(DateTimeOffset createdAt)`, `internal static bool TryParseName(string name, out DateTimeOffset createdAt)`, `internal static void RemoveStale(string directory, BackupScan scan)`, `internal static int Rotate(string directory, BackupScan scan, int keep)`, `internal static FileStream CreateTemporary(string directory, string name)`
- `public enum BackupCause { DirectoryMissing, DirectoryNotWritable, NotEnoughSpace, VolumeFull, CheckFailed, InTheWay, Interrupted, DatabaseError, WriteError }`
- `public static class BackupCauseText` — `public static string Of(BackupCause cause)`
- `public sealed class BackupSnapshot` — `public bool Enabled { get; init; }`, `public TimeSpan Interval { get; init; }`, `public BackupFile? Newest { get; init; }`, `public DateTimeOffset? FailedAt { get; init; }`, `public BackupCause? FailedCause { get; init; }`, `public DateTimeOffset? CheckFailedAt { get; init; }`
- `public sealed class BackupStatus` — `public BackupStatus(bool enabled, TimeSpan interval)`, `public BackupSnapshot Current { get; }`, `internal void Scanned(BackupFile? newest)`, `internal void Failed(DateTimeOffset at, BackupCause cause)`, `internal void Written(BackupFile file)`
- `public sealed class BackupProbes` — `public Func<string, long?> FreeSpace { get; init; } = Ingest.FreeSpace.Probe;`, `public Func<string, long?> Device { get; init; } = FileProbe.GetDevice;`, `public Func<string, long?> TotalSize { get; init; } = Ingest.FreeSpace.TotalProbe;`
- `Ingest.FreeSpace`: `internal static long? TotalProbe(string directory)` (`DriveInfo.TotalSize`; errors as the free-space probe)
- `public sealed class BackupRunner` — `public BackupRunner(IMaintenanceStore store, BackupSettings settings, BackupStatus status, BackupProbes probes, TimeProvider clock, ILogger logger)`, `internal Task RunIfDueAsync(CancellationToken cancellationToken)`
- `public sealed class VacuumRunner` — `internal const string CompactRemedy = "space is not returned to the volume until vandoxd compact has run with the service stopped";` (review round 1), `public VacuumRunner(IMaintenanceStore store, ILogger logger)`, `internal Task<bool> CheckModeAsync(CancellationToken cancellationToken)`, `internal Task RunAsync(CancellationToken cancellationToken)`
- `public sealed class MaintenanceService : BackgroundService` — `public MaintenanceService(BackupRunner? backups, VacuumRunner vacuum, BackupSettings? settings, TimeProvider clock, ILogger logger)`, `protected override Task ExecuteAsync(CancellationToken stoppingToken)`
- `Vandox.Backend.Overview`: `public sealed class OverviewBackup` — `public string Off { get; set; } = string.Empty;`, `public string LastBackup { get; set; } = string.Empty;`, `public bool Overdue { get; set; }`, `public string Integrity { get; set; } = string.Empty;`, `public string LastAttempt { get; set; } = string.Empty;`; `public static class OverviewBackupView` — `public const string Heading = "Backup";`, `public const string LastBackupLabel = "Last backup";`, `public const string IntegrityLabel = "Integrity check";` (read by the page; added in G2), `public static OverviewBackup Build(BackupSnapshot snapshot, DateTimeOffset now)`; `OverviewModel`: `public OverviewBackup Backup { get; set; } = new();`; `OverviewData`: `public BackupSnapshot Backup { get; set; } = new();`
- `Vandox.Backend.Cli`: `internal static class CompactCommand` — `internal static Task<int> RunAsync(string configPath, IEnumerable<KeyValuePair<string, string>> environment, TextWriter stdout, TextWriter stderr, ServeHooks hooks, CancellationToken cancellationToken)`, `internal static string FormatSummary(CompactResult result)`, `internal static Task<int> ReportAsync(CompactResult result, ILogger logger, TextWriter stdout)` (internal since G2, so each outcome's text is tested); `StoreCommand`: `internal static Task<int> RunConfiguredAsync(string configPath, IEnumerable<KeyValuePair<string, string>> environment, TextWriter stderr, ServeHooks hooks, Func<BackendConfig, ILogger, TimeProvider, Task<int>> run)`; `CommandOptions`: `public bool Compact { get; set; }`
- tools: `internal static class BackupBenchmark` — `internal static Task RunAsync(string directory, int size, CancellationToken cancellationToken)`; `Program`: `private static Task<int> RunBackupAsync(string[] args)`
- `BackendLog`: events 87–99 as in *Approach*, each a `[LoggerMessage]` extension (`BackupsOff`, `BackupsOn`, `BackupWritten`, `BackupFailed`, `BackupsRotated`, `BackupNamedInFuture`, `VacuumNotIncremental`, `VacuumReleased`, `VacuumStepBusy`, `VacuumStepFailed`, `CompactFailed`, `CompactNeedsSpace`, `CompactInterrupted`); since review round 1 `internal static partial void VacuumNotIncremental(this ILogger logger, string remedy)` with the message template "vacuum mode not incremental {Remedy}".

Real in the skeleton: the `ServeCommand` registrations, the `OverviewPage` injection, the `CommandLine`/`BackendApp` wiring, `WriterPragmas`, the `RetentionService` switch, the deploy files. No test is deferred.

## Test files

The files of the table, under `tests/Vandox.Core.Tests/`, `tests/Vandox.Storage.Tests/` and `tests/Vandox.Backend.Tests/` as
marked (unmarked ones: Backend), plus the double `tests/Vandox.Backend.Tests/ScriptedMaintenanceStore.cs` (its `CopyToAsync` writes bytes into the target and can run a
hook that swaps the temporary name; it records the order of its calls). `FileProbeTests.cs` and `FreeSpaceTests.cs` exist and are extended.

Existing call sites, adapted by the Tester: `OverviewPageHarness.cs` registers a `BackupStatus`; `BackendConfigLoaderTests`
(the exact key order at line 803, the example test at line 30 with the three backup keys and `/backups`); `CommandLineTests` where it
compares the full usage text. Kept unchanged: `RetentionServiceTests` (same busy behavior), `SqliteStoreRetentionTests` (its 10 %
allowance covers the pointer-map pages; the full suite shows it).

Files no unit test can cover: `tools/Vandox.StorageBenchmark/BackupBenchmark.cs` (a measurement program, as the other scenarios; run
by the Dev and the PM, fact 14); the smoke test lines are CI-only (above).

Lines no unit test can cover (Lead, G2; none carries text a criterion pins): `DatabaseCompactor`'s `WalNotEmpty` branch (its
exclusive lock keeps out every reader that could block the checkpoint; the rule is `CheckpointCompleted`, tested by DataRows) and the
cleanup after a failed rename; the `SqliteException` catches of `SqliteStore.CheckpointAsync` and `CopyToAsync` (no fault to inject
into the real engine); `FileProbe`'s non-Linux branches; `BackupRunner.RemoveTemporary`'s delete failure and the rotation failure in
`Finish` (an undeletable file needs another user than the test's, and CI may run as root). Covered by a test after all:
`CompactCommand.ReportAsync`'s `CheckFailed`, `WrongOwner` and `WalNotEmpty` branches — `CompactCommandReportsEachRefusal`
(Tester, DataRow per outcome: exit 1, the event-97 text of *Approach*, nothing on stdout), and `BackupRunnerMapsEachFailureToItsCause`
gains DataRows `IOException` with `HResult` 28 and 122 → `VolumeFull` (Tester; fact 25's `/dev/full` probe in the same file).

## Areas

- New area **Database maintenance** `docs/areas/database-maintenance.md (+1250 words)`: scope "backups of `vandox.db` (schedule,
  names, staging and copy, check, rotation, space, causes, status), vacuum passes, `vandoxd compact`, log lines"; it also states the
  G2 rules of *Approach* (scan every tick, the hour after a failure, `ENOSPC`/`EDQUOT` as a full volume, a failed rotation as a
  failed attempt beside the written backup, a leftover temporary file) and that a vacuum step runs its statement to the end;
  not here: options (configuration options), the page (overview page), the restore steps (`docs/INSTALL.md`). Index row in
  `docs/areas/README.md`.
- `docs/areas/storage.md (+60 words)`: the backup sentence points to the new area; `auto_vacuum` of new and existing files.
- `docs/areas/retention.md (+20 words)`: "nothing runs `VACUUM`" and "no backup function" become pointers.
- `docs/areas/configuration-options.md (+170 words)`: three rows and a short *Backup* subsection with the texts above.
- `docs/areas/backend-host.md (+120 words)`: `compact` sub-command and exit codes, the maintenance service in *Shutdown*, the
  `/backups` mount in *Compose file*, the smoke test additions.
- `docs/areas/web-ui-overview.md (+150 words)`: section *Backup* with its lines and layout.

## Documentation updates

Dev, after the code is green, against the code:
- the six area documents above and the index row;
- `docs/ARCHITECTURE.md`: the maintenance service beside retention (line 121), `IMaintenanceStore` in *Interfaces*, the sentence at
  line 530 (space returned in incremental mode), records 0234 and 0235 in the *Storage and retention* list;
- `README.md`: `vandoxd compact` in the command table (line 31), `backup.*` rows after `storage.directory` (line 100);
- `docs/INSTALL.md`: step 1 creates `backups/` with its owner; the `docker run` command and wizard list add `-v
  "$PWD/backups:/backups"`; *Back up* in *Next steps* points to a new section *Back up and restore* (space taken; restore for
  `docker run` and for Compose — named volume via `docker volume inspect -f '{{.Mountpoint}}' vandox_vandox-data`, or `./data`; the
  gap after a restore; a newer backup refused by an older build); *Upgrade*: for v0.3.0 re-create the container with the mount, then
  `compact` once (`docker run --rm` with the container's user, `--read-only --tmpfs /tmp`, data and configuration mounts; Compose:
  `docker compose run --rm vandoxd compact`, run as the container's user — `compact` refuses another one); blocks as *Shell
  procedures* says; the Compose steps say they were not dry-run; the restore section says that a file in a folder others can write
  was not necessarily written or checked by the service, so restore only from a folder only the container's user can write; the
  space figure of E12 (`backup.keep` + 2 while a backup runs);
- `docs/BENCHMARKS.md`: a *Backup* section with the `--backup` procedure and the Dev's dev-host row; after the dry run (Lead,
  *Benchmark*): the criterion measured with the write scenario during a real backup (its procedure and the PM's 2× pass condition), `--backup` as
  the backup's effect (ratio, a 1 GB store, no verdict), the reference row of the dry run, the real backup's duration and the result of
  the PM's run;
- `tools/Vandox.StorageBenchmark/BackupBenchmark.cs`: the verdict line and its constant removed (Dev);
- `docs/areas/database-maintenance.md`: "created `0600`" with the ACL case (fact 26); the name time is the start of the copy;
- `docs/areas/database-maintenance.md` (review round 1, +45 words), rows replaced as worded here: *Causes* — volume full: `a write
  to the backup file fails with ENOSPC or EDQUOT, or SQLite reports a full volume while writing the staging copy`; database error:
  `any other SQLite error, or an I/O error on the staging copy in the storage directory`; write error: `any other I/O error on the
  backup file, a copy whose length differs included`. *Log lines* — 90: `| 90 | error | `backup failed`: `Cause`, `Error` | a
  failed attempt; `Error` is the exception's message, or the cause's text above when the attempt failed without one (a failed
  check, short space, an entry in the way, a stop) |`; 93: `| 93 | warning | `vacuum mode not incremental`: `Remedy` | at start,
  database not in the mode; `Remedy` is `space is not returned to the volume until vandoxd compact has run with the service
  stopped` |`. `docs/INSTALL.md` (line 413) and `CHANGELOG.md` name the line by its `msg` and stay;
- `CHANGELOG.md` *Unreleased → Added*: one entry (backups, check, overview section, vacuum, `compact`, the new mount);
- `.squad/project.md` (+20 words), security area 9: add `backup.directory` (`src/Vandox.Backend/Maintenance/`, `DatabaseCopy`,
  `DatabaseCompactor`) and the link to `database-maintenance` — the Dev reports the exact text, the orchestrator writes it;
- Tester: `docs/UNIT_TESTS.md` (Test doubles +12 words): `ScriptedMaintenanceStore` in the database (C#) row.

`decision-check.py` fails on the area of records 0234 and 0235 until the Dev adds the index row.

## Architecture check

Kept: durability (`synchronous=FULL`); ingest waits at most one bounded step (a vacuum step is one writer transaction, the backup
takes no writer lock, the checkpoint never waits); the storage directory is never created and no link is followed; the four reader
slots stay (the backup has its own connection). New: the free-space floor also guards backups (E12); the storage directory holds
the staging files `vandox.db.backup` and `vandox.db.compact` (with `-journal`) during a backup or `compact`.

## Security considerations

- [x] Limits: `backup.keep` and `backup.interval` are checked on the YAML string; names match a fixed ASCII pattern; nothing is decoded.
- [x] User-visible texts: the overview shows fixed cause texts and generated names only; events 90, 96 and 97 carry the store's or
  the I/O exception's message, as the retention events do.
- Writes: SQLite opens paths only in `storage.directory` (the staging files, `CreateNew` `0600`); in `backup.directory` the service
  only creates the temporary file `CreateNew` `0600` and writes it through that handle, so a link planted there is never opened.
  Delete and rename touch only re-checked regular files of the service's patterns. Residual: a writer of the share can race the final
  rename inside that folder, and can place files under backup names (record 0234; the guide says to restore only from a folder only
  the container's user can write). Backups are created `0600`; on the NAS's ACL share the inherited ACL decides (fact 26), which the
  guide says how to check.
- `compact` refuses before writing as a user other than the owner of `vandox.db`, and renames only after a completed checkpoint left
  the `-wal` empty.

## Decision records

- `docs/decisions/0234-backups-are-made-with-vacuum-into-a-staging-file-in-the-storage-directory-and-copied-into-an-exclusively-created-file.md` (Proposed; renamed from its first draft's name)
- `docs/decisions/0235-free-pages-are-returned-by-incremental-vacuum-in-bounded-steps-and-an-existing-database-converts-only-through-vandoxd-compact.md` (Proposed)
- `docs/decisions/0212-…` (unreleased, consequence edited in place)

## Out of scope / follow-ups

As the spec; none.

## Security review

Security, plan review (`CHANGES_REQUIRED`, 2 blocking, 5 non-blocking):

- B1 — `VACUUM INTO` through `/proc/self/fd/<n>` does not confine the copy. Accepted, Option A: `VACUUM INTO` and `integrity_check`
  run on a `CreateNew` `0600` staging file `vandox.db.backup` in `storage.directory`; its bytes are copied through .NET handles into
  the `CreateNew` `0600` temporary file in `backup.directory`, flushed to disk, confirmed with `IsSameFile` and renamed. No path SQLite
  opens lies in the backup folder; its stale pattern loses `-journal`. Fact 5, record 0234 (options 4–6, *Consequences*) and the
  residual in *Security considerations* are corrected; E12 and the install guide count the staging copy (spec amendment of AC11, accepted by
  the Product Manager). Test: `SqliteStoreCopyToWritesOnlyIntoTargetWhenNameIsSwapped` (links at `<temp>`,
  `<temp> (deleted)`, `<temp>-journal` planted from `CopyStepTaken` after the unlink; nothing outside the temporary file, no `0644`
  file) and `BackupRunnerRefusesSwappedTemporaryName`. Option B (a private `0700` subfolder) lost: it holds only where the share
  enforces POSIX modes.
- B2 — the same-volume rule fails open on btrfs subvolumes. Accepted: one file system unless the devices **and** the `statfs` sizes
  both differ; unknown counts as one. With staging, the storage file system always keeps `ingest.min_free` after the copy. AC11 row
  "different device, same total size"; event 88 `SameVolume` = `true` on the NAS is a dry-run pass condition (fact 20).
- N1 — areas 2 and 13 added to *Security areas touched* as worded.
- N2 — accepted: `CheckpointCompleted` (column 0 is 0 and the `-wal` absent or empty) after the `TRUNCATE` checkpoint and again
  before `File.Move`; otherwise `WalNotEmpty`, unchanged, exit 1; test `DatabaseCompactorCheckpointCompletedOnlyWithEmptyWal`.
- N3 — accepted: `stat` and `synoacltool -get` in the dry-run checklist with the output recorded; the restore-guide sentence in
  *Documentation updates* and record 0234.
- N4 — accepted: `ownedByProcess` from `FileProbe.GetOwner` (`stx_uid`, offset 20) and `GetEffectiveUserId`; `WrongOwner` before
  anything is written, exit 1 with its message; tests `DatabaseCompactorRefusesOtherOwner`, `FileProbeGetOwnerIsEffectiveUser`. Choice
  left open: unknown owner or user (off Linux) does not refuse, since only development hosts lack `statx`.
- N5 — accepted: fact 11 covers `VACUUM INTO` of the staging file, its `integrity_check` and `DatabaseCompactor`, each polled with
  `SQLITE_TMPDIR` on an empty directory.

Security, delta round (`APPROVED`, 1 non-blocking; B1, B2 and N1–N5 confirmed resolved):

- Stale staging file removed only after the space check, so a crash leftover could block every later backup on a tight volume and
  `compact` likewise (against E13). Accepted, fixed now as recommended: `DatabaseCopy.RemoveStaging` is the one removal helper
  (regular files only, never followed); `IMaintenanceStore.RemoveStaleStaging()` removes `vandox.db.backup` and its `-journal`, and
  `BackupRunner` calls it with the stale-temporary removal before the space check; `DatabaseCompactor` removes `vandox.db.compact`
  and its `-journal` right after the exclusive lock, before any size is read. Tests: `BackupRunnerRemovesStaleStagingBeforeSpaceCheck`,
  `SqliteStoreRemoveStaleStagingRemovesRegularFilesNotLinks` and a stale-file DataRow of `DatabaseCompactorRefusesBelowNeededSpace`
  (*Tests per criterion*, AC4 and AC7).

## Challenge

Devil's Advocate, plan challenge (2 major, 4 minor):

1. Major — E12's device test fails open on btrfs subvolumes. Accepted as Security B2 (above): AC11 row "different device id, same
   file system", event 88 `SameVolume` recorded in the dry run.
2. Major — N1 is never checked. Accepted: the `--backup` scenario of the storage benchmark (*Approach*, *Benchmark*) measures the
   median of five before and during both copy stages on a store of about 1 GB; the Dev runs it in step 3, the PM on the reference
   host in the dry run (the self-contained build of `docs/BENCHMARKS.md`, no SDK needed); a median at or above 1 s goes to the Lead
   with the named fallback (pacing both stages).
3. Minor — AC6's exact shrink. Accepted: the test asserts `freelist_count` before − after equals the released count exactly, the
   file shorter by at least released × page size and the `-wal` at 0 bytes; the area document says "at least" (fact 21).
4. Minor — `compact`'s space need of one file size. Accepted: `NeededBytes` adds one page per `page_size / 5` pages and one page,
   stated in the area document and record 0235, tested at its threshold. Option A of B1 adds nothing to `compact`, whose staging file
   was already in the storage directory.
5. Minor — `CopyStepTaken` may never fire. Accepted: the Tester's store has enough rows that one table's copy runs past 1,000
   instructions and the test asserts the hook fired; the Dev attaches the handler at `ReaderQuery.ProgressInstructions`, never smaller
   (fact 22).
6. Minor — `SqliteStoreRestoredOlderCopyMigrates` needs `schema_version` 17. Accepted: set in `meta` as `SqliteStoreOpenTests.cs:175`.
