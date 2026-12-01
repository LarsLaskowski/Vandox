# Plan: Database maintenance and backup

Source: Issue #55 | [spec.md](spec.md)
Tier: security — the change adds a guard that confines where the service writes and deletes files (only inside `backup.directory`, never through a link, only names of its own patterns) and a command that replaces `vandox.db`.
Security areas touched: 9 (file writes: backup files, rotation, `vandoxd compact`), 10 (parsing of external input: the `backup.*` options), 3 (web UI login: a new section of the overview page under `Components/Pages/`), 12 (logging: new log lines), Docker/CI configuration (`deploy/backend/docker-compose.yml`, `deploy/backend/vandoxd.yaml`, `.github/scripts/smoke-test-backend.sh`)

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
| 5 | `VACUUM INTO` follows a link at the target name; through `/proc/self/fd/<n>` of an `O_EXCL` file it writes into that inode after the name was swapped for a link. | probe | confirmed |
| 6 | `VACUUM INTO` reads one snapshot while another connection commits. | probe: 154 inserts during a 0.136 s copy, copy passes `integrity_check`; AC1 test | confirmed |
| 7 | `incremental_vacuum(N)` releases one page per returned row, so every row must be read. | to verify: AC6 test asserts the released count on Microsoft.Data.Sqlite (Tester, step 5); probe: 1 page with one step, 2,048 with all rows | unverified |
| 8 | Released pages leave the file only at a checkpoint; `wal_checkpoint(TRUNCATE)` returns busy=1 and keeps the `-wal` while a reader holds a snapshot. | probe | confirmed |
| 9 | `locking_mode=EXCLUSIVE` gets `SQLITE_BUSY` at `BEGIN EXCLUSIVE` while another WAL connection is open (idle too) and then keeps others out. | probe; AC7 test | confirmed |
| 10 | The progress handler interrupts `VACUUM INTO` and `integrity_check`. | to verify: AC4 cancel tests (Tester, step 5) | unverified |
| 11 | `VACUUM INTO` writes no file to SQLite's temp directory (`/tmp`, a `tmpfs` in the container). | to verify: Dev, step 6, copies a store of about 200 MB with `SQLITE_TMPDIR` on an empty scratch directory and polls it; result in the area document | unverified |
| 12 | `struct statx` holds `stx_dev_major`/`stx_dev_minor` at offsets 136/140; bind mounts of one file system share them. | to verify: `FileProbeTests` (Tester, step 5) and `SameVolume` of event 88 in the dry run; Linux uapi header, from memory | unverified |
| 13 | `SQLITE_FULL` reaches the caller of `VACUUM INTO` on a full target volume. | to verify: no test can fill a volume; the scripted store tests the mapping (if wrong, the cause is `DatabaseError`) | unverified |
| 14 | Incremental mode costs little on the write path. | to verify: Dev, step 6, storage benchmark median of five on the dev host before and after; more than 3 % slower goes to the Lead (reference host: 906–936 ms of 1 s) | unverified |
| 15 | Busy is `SqliteErrorCode` 5; free space is `DriveInfo(path).AvailableFreeSpace`. | `RetentionService.IsBusy`; `Ingest/FreeSpace.cs` | confirmed |
| 16 | The PM's container matches the `docker run` command of `docs/INSTALL.md` step 4 (host `data/` at `/data`, `--user`). | to verify: the dry run records the data mount and user; spec N7 | unverified |
| 17 | Every guide block (restore, mount, compact) works as written on the NAS; the compose variant is not dry-run. | to verify: dry run (`docker run` variant) | unverified |
| 18 | Record 0212 is unreleased. | `git tag --contains` of its commit: empty | confirmed |
| 19 | The example `vandoxd.yaml` sets every key but two; the key order is asserted. | `BackendConfigLoaderTests.cs:53,803` | confirmed |

## Tests per criterion

| AC | Test(s) | Test file |
| -- | ------- | --------- |
| AC1 | `SqliteStoreCopyToWritesCheckedCopyWhileBatchesCommit` (a batch committed from `CopyStepTaken` is acknowledged and absent from the copy; check passes; `0600`); `DatabaseCopyWritesThroughHandleWhenNameIsSwapped` (Linux); `BackupRunnerWritesDueBackupUnderItsName`; `BackupRunnerIsDueAfterIntervalAndNotBefore`; `BackupFolderNamesParseAndFormat`; CI: smoke test finds `backups/vandox-*.db`, mode `0600` | `SqliteStoreMaintenanceTests.cs`, `DatabaseCopyTests.cs` (Storage); `BackupRunnerTests.cs`, `BackupFolderTests.cs` (Backend); smoke test |
| AC2 | `SqliteStoreRestoredCopyOpensWithItsDataAndOpensSequenceGap` (seq 15 after 1–10 → gap 11–14); `SqliteStoreRestoredOlderCopyMigrates` (`RetentionSamples.UndoStepEighteen` on the copy) | `SqliteStoreMaintenanceTests.cs` |
| AC3 | `BackupFolderRotateKeepsNewestAndTouchesNoOtherFile` (other names, links and directories with backup names untouched); `BackupRunnerRotatesOnlyAfterPassedCheck` | `BackupFolderTests.cs`, `BackupRunnerTests.cs` |
| AC4 | `BackupRunnerMapsEachFailureToItsCause` (DataRow per cause); `BackupRunnerRetriesAfterOneHourWithinRun`; `BackupFolderRemovesStaleTemporaryFilesNotLinks`; `SqliteStoreCopyToRemovesTemporaryFileWhenCancelled` (cancel from `CopyStepTaken`) | `BackupRunnerTests.cs`, `BackupFolderTests.cs`, `SqliteStoreMaintenanceTests.cs` |
| AC5 | `BackendConfigLoaderReadsBackupOptions`; `BackendConfigLoaderRefusesBackupOptions`; `BackupConfigParsesKeep`; `BackupSettingsFromConfigIsNullWithoutDirectory`; `MaintenanceServiceLogsBackupsOffAndOn`; adapted `BackendConfigKeysListErrorLogPathsBeforeTimeZone` and the example test; CI: smoke test | `BackendConfigLoaderTests.cs`, `BackupConfigTests.cs` (Core); `BackupSettingsTests.cs`, `MaintenanceServiceTests.cs` (Backend) |
| AC6 | `SqliteStoreOpenCreatesDatabaseInIncrementalVacuumMode`; `SqliteStoreVacuumStepReleasesPagesAndCheckpointTruncates` (released = min(free, pages); file shorter by released × page size; `-wal` 0 bytes); `SqliteStoreCheckpointReportsBusyWithoutWaitingForReader`; `VacuumRunnerStepsBoundedAndCheckpointsAfterPass`; `VacuumRunnerRetriesPendingCheckpointBeforeSteps`; `VacuumRunnerStopsPassWhenBusy` | `SqliteStoreOpenTests.cs`, `SqliteStoreMaintenanceTests.cs` (Storage); `VacuumRunnerTests.cs` |
| AC7 | `DatabaseCompactorConvertsAndShrinksLegacyDatabase` (legacy file: WAL set before the store opens it; after: mode 2, same records, no temporary file, `0600`); `DatabaseCompactorLeavesIncrementalDatabaseUnchanged`; `DatabaseCompactorRefusesWhileStoreIsOpen` (busy, unchanged); `DatabaseCompactorRefusesBelowNeededSpace` (needed − 1 and unknown refused, needed compacts); `DatabaseCompactorRefusesLinks`; `VacuumRunnerWarnsWhenNotIncremental`; `CompactCommandPrintsSizesAndExitCodes`; `CommandLineParsesCompact`; CI: smoke test runs `compact` in the container | `DatabaseCompactorTests.cs` (Storage); `VacuumRunnerTests.cs`, `CompactCommandTests.cs`, `CommandLineTests.cs` |
| AC8 | `OverviewBackupViewDescribesEachState` (DataRow per state of AC8); `OverviewPageShowsBackupSection` | `OverviewBackupViewTests.cs`, `OverviewPageTests.cs` |
| AC9 | manual: the Product Manager's dry run on the Synology NAS with the image built from the stamped head (below) | — |
| AC10 | `BackupRunnerLogsWrittenRotatedFailedAndFuture`; `VacuumRunnerLogsReleasedBytes`; `CompactCommandLogsFailures`; `FileProbeGetDeviceComparesFileSystems` | `BackupRunnerTests.cs`, `VacuumRunnerTests.cs`, `CompactCommandTests.cs`, `FileProbeTests.cs` (Core) |
| AC11 | `BackupRunnerRefusesShortSpace` (same, other and unknown device; unknown free space; one byte short refused, exact accepted); `BackupFolderScanIgnoresFutureNames` and `BackupRunnerWarnsAboutFutureName` | `BackupRunnerTests.cs`, `BackupFolderTests.cs` |

**Shell procedures** (`docs/INSTALL.md`: restore, mount, compact): each block is one `&&` chain whose first link checks its
variables (`test -f "$BACKUP"`, `test -d "$DATA"`, `test -n "$VANDOX_USER"`). (a) All lines at once and (b) one at a time behave alike;
(c) a failing link stops the chain, and every prefix leaves a state the block runs again from (at worst a stopped container);
(d) a lost variable fails the first link before anything changes. Held by the dry run only (the PM runs (c) and (d) once each); the
smoke test lines are CI-only.

## Approach

**Storage (`src/Vandox.Storage`).**
- `WriterPragmas` starts with `PRAGMA auto_vacuum=INCREMENTAL;` before the WAL pragma: effective only for a file without content.
- `DatabaseCopy.WriteAsync` (shared by the backup and `compact`): create the temporary file with `FileMode.CreateNew`, mode `0600`
  (as `DatabaseFile`); `VACUUM INTO $target` with `$target` = `/proc/self/fd/<n>` of that handle on Linux, the path elsewhere; flush
  the handle to disk; `CheckAsync` opens a read-only connection to the same target, attaches the progress handler and runs `PRAGMA
  integrity_check(1)` (passed when the one row is `ok`); before `Passed` it confirms `FileProbe.IsSameFile(temp, handle)`. On a failed check or any
  exception it deletes the temporary file if the name is still its own, then returns `CheckFailed` or rethrows. `firstStep` is called
  once from the source's progress handler (test hook).
- `SqliteStore.CopyToAsync` opens its own connection (`ReadWrite`, pooling off, busy timeout 5 s, not `query_only`), attaches the
  progress handler with `CopyStepTaken` as first step, calls `DatabaseCopy.WriteAsync`; SQLite errors become `StoreException`
  ("store: backup: …"), cancellation through `ReaderQuery.Translate`. It holds no reader slot and not the writer lock.
- `VacuumStepAsync(pages)` runs `PRAGMA incremental_vacuum($pages)` under the writer lock in one immediate transaction (as
  `RunRetentionAsync`), reading every row, and returns `freelist_count` before minus after. `pages` is 1 to `MaxVacuumStepPages`.
- `CheckpointAsync` under the writer lock: `PRAGMA busy_timeout=0`, `PRAGMA wal_checkpoint(TRUNCATE)`, `PRAGMA busy_timeout=5000`
  (restored in `finally`); `true` when the first column is 0. It never waits for a reader.
- `VacuumStateAsync` reads `auto_vacuum`, `page_size`, `freelist_count` on a reader.
- `DatabaseCompactor.CompactAsync`: `DatabaseFile.RequireExisting` (regular `vandox.db`, `-wal`/`-shm` regular if present); remove a
  stale regular `vandox.db.compact` and its `-journal`; open a connection with `locking_mode=EXCLUSIVE` and `BEGIN EXCLUSIVE; COMMIT`
  (busy → `StoreException` with `IsBusy`); mode 2 → `AlreadyIncremental`; `BytesBefore` = `vandox.db` + `-wal`; free space below
  `BytesBefore` or unknown → `NotEnoughSpace`; `wal_checkpoint(TRUNCATE)`; `PRAGMA auto_vacuum=INCREMENTAL`; `DatabaseCopy.WriteAsync`
  to `vandox.db.compact`; on `Passed` `File.Move(temp, vandox.db, overwrite: true)` while the lock is held, then close. Need: one file size (E11).
- `StoreException.IsBusy` (inner `SqliteException` code 5) and `IsFull` (13); `RetentionService` uses `IsBusy` instead of its private copy.

**Core.** `BackupConfig` and its validation in `BackendConfigLoader` (keys after `storage.directory`); `FileProbe.GetDevice`.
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
  only); required space = `GetDatabaseBytes()`, plus `MinFreeBytes` when `Device(backup)` equals `Device(storage)` or either is
  unknown; free unknown or short → `NotEnoughSpace`; stamp = now truncated to the second (UTC); final name taken (any entry) →
  `InTheWay`; `CopyToAsync(temp)`; `Passed` → `File.Move(temp, final, overwrite: false)`, event 89, `Written`, rotation (event 91 when it
  deleted any). Cause mapping: `DirectoryNotFoundException` or scan of a non-directory → `DirectoryMissing`;
  `UnauthorizedAccessException` → `DirectoryNotWritable`; `IOException` with an entry at the temporary or final name → `InTheWay`,
  other `IOException` → `WriteError`; `StoreException.IsFull` → `VolumeFull`, other `StoreException` → `DatabaseError`;
  `CheckFailed` → `CheckFailed` (also `CheckFailedAt`); cancellation while stopping → `Interrupted`. Each failure: event 90,
  `Status.Failed`. Each future name: event 92.
- `BackupFolder`: name `vandox-yyyyMMddTHHmmssZ.db` (regex `^vandox-[0-9]{8}T[0-9]{6}Z\.db$`, parsed exactly, invariant culture),
  temporary `<name>.tmp`, stale pattern `^vandox-[0-9]{8}T[0-9]{6}Z\.db\.tmp(-journal)?$`. Scan reads names in the one directory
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
  `StoreCommand.RunAsync`, which then calls it). Stdout `Size before:         <n> bytes\nSize after:          <n> bytes\n` or `The
  database is already in incremental vacuum mode; nothing to do.\n`, exit 0. Failures exit 1 with event 97 `{Error}` (busy: `the
  database is in use; stop the service first`; check failed: `the integrity check of the compacted copy failed; the database is
  unchanged`; other: the store's message), event 98 for space, event 99 when interrupted.

Log lines (`BackendLog`, logger `maintenance`; compact: `vandoxd`): 87 information `backups off`; 88 information `backups on
{Directory} {Interval} {Keep} {SameVolume}`; 89 information `backup written {File} {Bytes} {Seconds}`; 90 error `backup failed {Cause}
{Error}` (`{Error}` empty for `CheckFailed` and `NotEnoughSpace`); 91 information `backups rotated {Deleted}`; 92 warning `backup named
in the future {File}`; 93 warning `vacuum mode not incremental`; 94 information `vacuum released {Bytes}`; 95 warning `vacuum step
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

**Dry run (AC9, Product Manager, before step 8).** The orchestrator hands over `vandox:pr` built from the stamped head as a
`docker save` tar (*An artifact the Product Manager cannot build*). Checklist: the container's data mount and user (fact 16); re-create
it with `/backups` per the guide; `SameVolume` in event 88; a backup on disk and on the overview; a restore per the guide with its data
and gap; `compact` per the upgrade notes; (c) and (d) once each. A deviation is fixed in the guide before step 8.

Early draft PR: yes

## Options considered

- Backup method (OQ4) and the target's opening: online backup API, file copy after a checkpoint, `VACUUM INTO` by path, through the
  handle (chosen) — record 0234.
- Conversion and vacuum: at start-up (PM), in-place `VACUUM` (copy in `/tmp`, RAM), `VACUUM INTO` plus rename (chosen);
  `auto_vacuum=FULL` against bounded steps (chosen) — record 0235.
- Same volume: mount points (each bind mount is one) against the `statx` device (chosen).
- Overview source: a directory listing per refresh of every open page against the service's status of the last tick (chosen).
- Checkpoint: with the 5 s busy timeout (ingest waits behind a reader) against no wait and a retry (chosen).

## Affected projects and types

| Project | Type / file | Change |
| ------- | ----------- | ------ |
| Vandox.Core | `Configuration/BackupConfig.cs` (new), `BackendConfig.cs`, `BackendConfigLoader.cs`, `IO/FileProbe.cs` | options, validation, device probe |
| Vandox.Storage | `IMaintenanceStore.cs`, `BackupCopyOutcome.cs`, `VacuumState.cs`, `DatabaseCopy.cs`, `DatabaseCompactor.cs`, `CompactResult.cs`, `CompactOutcome.cs` (new); `SqliteStore.cs`, `StoreException.cs`, `StorageLimits.cs`, `DatabaseFile.cs` | copy, check, vacuum, compact |
| Vandox.Backend | `Maintenance/` (new: `MaintenanceService`, `BackupRunner`, `VacuumRunner`, `BackupFolder`, `BackupScan`, `BackupFile`, `BackupSettings`, `BackupProbes`, `BackupStatus`, `BackupSnapshot`, `BackupCause`, `BackupCauseText`); `Overview/OverviewBackupView.cs`, `OverviewBackup.cs` (new), `OverviewModel.cs`, `OverviewData.cs`, `OverviewView.cs`; `Components/Pages/OverviewPage.razor(.cs)`; `Cli/CompactCommand.cs` (new), `StoreCommand.cs`, `CommandLine.cs`, `CommandOptions.cs`; `Hosting/BackendApp.cs`, `ServeCommand.cs`, `BackendLog.cs`; `Retention/RetentionService.cs` | service, page, command |
| deploy, CI | `deploy/backend/docker-compose.yml`, `deploy/backend/vandoxd.yaml`, `.github/scripts/smoke-test-backend.sh` | mount, example, smoke test |

## Signatures (for the Dev's skeleton)

Vandox.Core:
- `public sealed class BackupConfig` — `[ConfigKey("directory")] public string? Directory { get; set; }`, `[ConfigKey("interval")] public string Interval { get; set; } = "24h";`, `[ConfigKey("keep")] public string Keep { get; set; } = "7";`, `public TimeSpan GetInterval()`, `public int GetKeep()`, `public static bool TryParseKeep(string text, out int keep)`
- `BackendConfig`: `[ConfigKey("backup")] public BackupConfig Backup { get; } = new();`
- `FileProbe`: `public static long? GetDevice(string path)`, `public static bool IsSameFile(string path, SafeFileHandle handle)` (regular, not followed, same device and inode)

Vandox.Storage:
- `public interface IMaintenanceStore` — `long GetDatabaseBytes();`, `Task<BackupCopyOutcome> CopyToAsync(string temporaryPath, CancellationToken cancellationToken);`, `Task<VacuumState> VacuumStateAsync(CancellationToken cancellationToken);`, `Task<long> VacuumStepAsync(int pages, CancellationToken cancellationToken);`, `Task<bool> CheckpointAsync(CancellationToken cancellationToken);` (implemented by `SqliteStore`)
- `public enum BackupCopyOutcome { Passed, CheckFailed }`
- `public sealed class VacuumState` — `public bool Incremental { get; init; }`, `public long PageSize { get; init; }`, `public long FreePages { get; init; }`
- `SqliteStore`: `internal Action? CopyStepTaken { get; set; }`
- `internal static class DatabaseCopy` — `internal static Task<BackupCopyOutcome> WriteAsync(SqliteConnection source, string temporaryPath, Action? firstStep, CancellationToken cancellationToken)`, `internal static Task<bool> CheckAsync(string databasePath, CancellationToken cancellationToken)`
- `public static class DatabaseCompactor` — `public static Task<CompactResult> CompactAsync(string directory, Func<string, long?> freeSpace, CancellationToken cancellationToken)`
- `public sealed class CompactResult` — `public CompactOutcome Outcome { get; init; }`, `public long BytesBefore { get; init; }`, `public long BytesAfter { get; init; }`, `public long BytesNeeded { get; init; }`, `public long? BytesAvailable { get; init; }`
- `public enum CompactOutcome { Compacted, AlreadyIncremental, NotEnoughSpace, CheckFailed }`
- `StoreException`: `public bool IsBusy { get; }`, `public bool IsFull { get; }`
- `StorageLimits`: `public const int MaxVacuumStepPages = 2048;`
- `DatabaseFile`: `internal static void RequireExisting(string path)`

Vandox.Backend (`Vandox.Backend.Maintenance` unless named):
- `public sealed class BackupSettings` — `public string Directory { get; init; } = string.Empty;`, `public string StorageDirectory { get; init; } = string.Empty;`, `public TimeSpan Interval { get; init; }`, `public int Keep { get; init; }`, `public long MinFreeBytes { get; init; }`, `public static BackupSettings? FromConfig(BackendConfig config)`
- `public sealed class BackupFile` — `public string Name { get; init; } = string.Empty;`, `public DateTimeOffset CreatedAt { get; init; }`, `public long Bytes { get; init; }`
- `public sealed class BackupScan` — `public IReadOnlyList<BackupFile> Backups { get; init; } = [];`, `public IReadOnlyList<string> Future { get; init; } = [];`, `public IReadOnlyList<string> Stale { get; init; } = [];`, `public BackupFile? Newest { get; }`
- `internal static class BackupFolder` — `internal static BackupScan Scan(string directory, DateTimeOffset now)`, `internal static string FileName(DateTimeOffset createdAt)`, `internal static string TemporaryName(DateTimeOffset createdAt)`, `internal static bool TryParseName(string name, out DateTimeOffset createdAt)`, `internal static void RemoveStale(string directory, BackupScan scan)`, `internal static int Rotate(string directory, BackupScan scan, int keep)`
- `public enum BackupCause { DirectoryMissing, DirectoryNotWritable, NotEnoughSpace, VolumeFull, CheckFailed, InTheWay, Interrupted, DatabaseError, WriteError }`
- `public static class BackupCauseText` — `public static string Of(BackupCause cause)`
- `public sealed class BackupSnapshot` — `public bool Enabled { get; init; }`, `public TimeSpan Interval { get; init; }`, `public BackupFile? Newest { get; init; }`, `public DateTimeOffset? FailedAt { get; init; }`, `public BackupCause? FailedCause { get; init; }`, `public DateTimeOffset? CheckFailedAt { get; init; }`
- `public sealed class BackupStatus` — `public BackupStatus(bool enabled, TimeSpan interval)`, `public BackupSnapshot Current { get; }`, `internal void Scanned(BackupFile? newest)`, `internal void Failed(DateTimeOffset at, BackupCause cause)`, `internal void Written(BackupFile file)`
- `public sealed class BackupProbes` — `public Func<string, long?> FreeSpace { get; init; } = Ingest.FreeSpace.Probe;`, `public Func<string, long?> Device { get; init; } = FileProbe.GetDevice;`
- `public sealed class BackupRunner` — `public BackupRunner(IMaintenanceStore store, BackupSettings settings, BackupStatus status, BackupProbes probes, TimeProvider clock, ILogger logger)`, `internal Task RunIfDueAsync(CancellationToken cancellationToken)`
- `public sealed class VacuumRunner` — `public VacuumRunner(IMaintenanceStore store, ILogger logger)`, `internal Task<bool> CheckModeAsync(CancellationToken cancellationToken)`, `internal Task RunAsync(CancellationToken cancellationToken)`
- `public sealed class MaintenanceService : BackgroundService` — `public MaintenanceService(BackupRunner? backups, VacuumRunner vacuum, BackupSettings? settings, TimeProvider clock, ILogger logger)`, `protected override Task ExecuteAsync(CancellationToken stoppingToken)`
- `Vandox.Backend.Overview`: `public sealed class OverviewBackup` — `public string Off { get; set; } = string.Empty;`, `public string LastBackup { get; set; } = string.Empty;`, `public bool Overdue { get; set; }`, `public string Integrity { get; set; } = string.Empty;`, `public string LastAttempt { get; set; } = string.Empty;`; `public static class OverviewBackupView` — `public static OverviewBackup Build(BackupSnapshot snapshot, DateTimeOffset now)`; `OverviewModel`: `public OverviewBackup Backup { get; set; } = new();`; `OverviewData`: `public BackupSnapshot Backup { get; set; } = new();`
- `Vandox.Backend.Cli`: `internal static class CompactCommand` — `internal static Task<int> RunAsync(string configPath, IEnumerable<KeyValuePair<string, string>> environment, TextWriter stdout, TextWriter stderr, ServeHooks hooks, CancellationToken cancellationToken)`, `internal static string FormatSummary(CompactResult result)`; `StoreCommand`: `internal static Task<int> RunConfiguredAsync(string configPath, IEnumerable<KeyValuePair<string, string>> environment, TextWriter stderr, ServeHooks hooks, Func<BackendConfig, ILogger, TimeProvider, Task<int>> run)`; `CommandOptions`: `public bool Compact { get; set; }`
- `BackendLog`: events 87–99 as in *Approach*, each a `[LoggerMessage]` extension (`BackupsOff`, `BackupsOn`, `BackupWritten`, `BackupFailed`, `BackupsRotated`, `BackupNamedInFuture`, `VacuumNotIncremental`, `VacuumReleased`, `VacuumStepBusy`, `VacuumStepFailed`, `CompactFailed`, `CompactNeedsSpace`, `CompactInterrupted`).

Real in the skeleton: the `ServeCommand` registrations, the `OverviewPage` injection, the `CommandLine`/`BackendApp` wiring, `WriterPragmas`, the `RetentionService` switch, the deploy files. No test is deferred.

## Test files

The files of the table, under `tests/Vandox.Core.Tests/`, `tests/Vandox.Storage.Tests/` and `tests/Vandox.Backend.Tests/` as
marked (unmarked ones: Backend), plus the double `tests/Vandox.Backend.Tests/ScriptedMaintenanceStore.cs`.

Existing call sites, adapted by the Tester: `OverviewPageHarness.cs` registers a `BackupStatus`; `BackendConfigLoaderTests`
(the exact key order at line 803, the example test at line 30 with the three backup keys and `/backups`); `CommandLineTests` where it
compares the full usage text. Kept unchanged: `RetentionServiceTests` (same busy behavior), `SqliteStoreRetentionTests` (its 10 %
allowance covers the pointer-map pages; the full suite shows it).

Files no unit test can cover: none (the smoke test lines are CI-only, above).

## Areas

- New area **Database maintenance** `docs/areas/database-maintenance.md (+1100 words)`: scope "backups of `vandox.db` (schedule,
  names, copy, check, rotation, space, causes, status), vacuum passes, `vandoxd compact`, log lines";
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
  `docker compose run --rm vandoxd compact`); blocks as *Shell procedures* says; the Compose steps say they were not dry-run;
- `CHANGELOG.md` *Unreleased → Added*: one entry (backups, check, overview section, vacuum, `compact`, the new mount);
- `.squad/project.md` (+20 words), security area 9: add `backup.directory` (`src/Vandox.Backend/Maintenance/`, `DatabaseCopy`,
  `DatabaseCompactor`) and the link to `database-maintenance` — the Dev reports the exact text, the orchestrator writes it;
- Tester: `docs/UNIT_TESTS.md` (Test doubles +12 words): `ScriptedMaintenanceStore` in the database (C#) row.

`decision-check.py` fails on the area of records 0234 and 0235 until the Dev adds the index row.

## Architecture check

Kept: durability (`synchronous=FULL`); ingest waits at most one bounded step (a vacuum step is one writer transaction, the backup
takes no writer lock, the checkpoint never waits); the storage directory is never created and no link is followed; the four reader
slots stay (the backup has its own connection). New: the free-space floor also guards backups on the same volume (E12).

## Security considerations

- [x] Limits: `backup.keep` and `backup.interval` are checked on the YAML string; names match a fixed ASCII pattern; nothing is decoded.
- [x] User-visible texts: the overview shows fixed cause texts and generated names only; events 90, 96 and 97 carry the store's or
  the I/O exception's message, as the retention events do.
- Writes: only `CreateNew` files inside `backup.directory` or `storage.directory`; the copy goes through the created handle; delete
  and rename touch only re-checked regular files of the service's patterns. Residual: a writer of the share can race the final rename
  inside that folder (record 0234). Backups are `0600`; who else reads the share is the operator's setting (the guide says so).

## Decision records

- `docs/decisions/0234-backups-are-written-with-vacuum-into-through-the-handle-of-an-exclusively-created-file-and-checked-before-they-are-named.md` (Proposed)
- `docs/decisions/0235-free-pages-are-returned-by-incremental-vacuum-in-bounded-steps-and-an-existing-database-converts-only-through-vandoxd-compact.md` (Proposed)
- `docs/decisions/0212-…` (unreleased, consequence edited in place)

## Out of scope / follow-ups

As the spec; none.
