using System.Globalization;
using System.Runtime.Versioning;

using Microsoft.Data.Sqlite;

using Vandox.Core.IO;

namespace Vandox.Storage.Tests;

/// <summary>
/// Tests for the backup copy, the vacuum steps and the checkpoint of <see cref="SqliteStore"/> (<see cref="IMaintenanceStore"/>)
/// </summary>
[TestClass]
[OSCondition(OperatingSystems.Linux)]
[SupportedOSPlatform("linux")]
public class SqliteStoreMaintenanceTests
{
    #region Constants

    private const string TemporaryName = "vandox-20261201T200000Z.db.tmp";

    private const string CountRecords = "SELECT count(*) FROM records";

    private const string Outside = "outside";

    private const string StagingLink = "staging link";

    private const string JournalLink = "journal link";

    #endregion // Constants

    #region Properties

    /// <summary>
    /// Gets or sets the context of the running test.
    /// </summary>
    public TestContext TestContext { get; set; } = null!;

    #endregion // Properties

    #region Methods

    /// <summary>
    /// A copy reads one snapshot while a batch is stored and acknowledged during it: the hook of the copy fires, the copy passes the integrity check without the batch, and the staging file is gone.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC1")]
    public async Task SqliteStoreCopyToWritesCheckedCopyWhileBatchesCommit()
    {
        // Arrange
        using var storage = new TempDirectory();
        using var share = new TempDirectory();
        using var check = new TempDirectory();
        await using var store = await SqliteStore.OpenAsync(storage.Path, TestContext.CancellationToken);
        using var release = new ManualResetEventSlim();
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var committedDuringCopy = false;
        var written = false;

        await MaintenanceSamples.WriteRecordsAsync(store, MaintenanceSamples.ManyRecords, TestContext.CancellationToken);

        store.CopyStepTaken = () =>
                              {
                                  calls++;
                                  reached.TrySetResult();
                                  release.Wait(TimeSpan.FromSeconds(30), TestContext.CancellationToken);
                                  committedDuringCopy = Volatile.Read(ref written);
                              };

        await using var target = MaintenanceSamples.CreateTarget(Path.Combine(share.Path, TemporaryName));

        // Act
        var copy = Task.Run(() => store.CopyToAsync(target, TestContext.CancellationToken), TestContext.CancellationToken);

        await Task.WhenAny(reached.Task, copy);

        var result = reached.Task.IsCompleted ? await store.WriteBatchAsync(TimelineSamples.Run(MaintenanceSamples.ManyRecords + 1, 1, Samples.Base.AddHours(2)), TestContext.CancellationToken) : default;

        Volatile.Write(ref written, true);
        release.Set();

        var outcome = await copy;

        store.CopyStepTaken = null;

        var saved = Path.Combine(check.Path, "copy.db");

        await MaintenanceSamples.SaveAsync(target, saved, TestContext.CancellationToken);

        // Assert
        Assert.AreEqual(1, calls, "the hook of the copy fires once");
        Assert.IsTrue(committedDuringCopy, "the batch is stored while the copy runs");
        Assert.AreEqual(1, result.Stored, "the batch is acknowledged as stored");
        Assert.AreEqual(0, result.Duplicates, "the batch holds no duplicate");
        Assert.AreEqual(BackupCopyOutcome.Passed, outcome, "the copy passes its check");
        Assert.AreEqual("ok", await MaintenanceSamples.IntegrityAsync(saved, TestContext.CancellationToken), "the bytes of the target pass the integrity check");
        Assert.AreEqual(MaintenanceSamples.ManyRecords.ToString(CultureInfo.InvariantCulture), await MaintenanceSamples.ScalarAsync(saved, CountRecords, TestContext.CancellationToken), "the copy holds the snapshot without the batch stored during it");
        Assert.AreEqual((MaintenanceSamples.ManyRecords + 1).ToString(CultureInfo.InvariantCulture), await MaintenanceSamples.ScalarAsync(Path.Combine(storage.Path, StorageLimits.FileName), CountRecords, TestContext.CancellationToken), "the database holds the batch");
        Assert.AreSequenceEqual([StorageLimits.FileName, $"{StorageLimits.FileName}-shm", $"{StorageLimits.FileName}-wal"], MaintenanceSamples.Names(storage.Path), "no staging file is left in the storage directory");
    }

    /// <summary>
    /// When the temporary name is unlinked during the copy and links are planted at it, at its <c>(deleted)</c> name and at its <c>-journal</c>, nothing is written through them: the bytes go only into the open file.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC1")]
    [TestCategory("AC4")]
    public async Task SqliteStoreCopyToWritesOnlyIntoTargetWhenNameIsSwapped()
    {
        // Arrange
        using var storage = new TempDirectory();
        using var share = new TempDirectory();
        using var outside = new TempDirectory();
        using var check = new TempDirectory();
        await using var store = await SqliteStore.OpenAsync(storage.Path, TestContext.CancellationToken);
        var temporary = Path.Combine(share.Path, TemporaryName);
        string[] planted = [TemporaryName, $"{TemporaryName} (deleted)", $"{TemporaryName}{MaintenanceSamples.JournalSuffix}"];
        var calls = 0;

        await MaintenanceSamples.WriteRecordsAsync(store, MaintenanceSamples.ManyRecords, TestContext.CancellationToken);

        await using var target = MaintenanceSamples.CreateTarget(temporary);

        store.CopyStepTaken = () =>
                              {
                                  calls++;
                                  File.Delete(temporary);

                                  for (var index = 0; index < planted.Length; index++)
                                  {
                                      File.CreateSymbolicLink(Path.Combine(share.Path, planted[index]), Path.Combine(outside.Path, $"{Outside}-{index}"));
                                  }
                              };

        // Act
        var outcome = await Task.Run(() => store.CopyToAsync(target, TestContext.CancellationToken), TestContext.CancellationToken);

        store.CopyStepTaken = null;

        var saved = Path.Combine(check.Path, "copy.db");

        await MaintenanceSamples.SaveAsync(target, saved, TestContext.CancellationToken);

        // Assert
        Assert.AreEqual(1, calls, "the hook of the copy fires once");
        Assert.AreEqual(BackupCopyOutcome.Passed, outcome, "the copy passes its check");
        Assert.IsEmpty(MaintenanceSamples.Names(outside.Path), "nothing is created through a planted link");
        Assert.AreSequenceEqual(planted.Order(StringComparer.Ordinal).ToList(), MaintenanceSamples.Names(share.Path), "the share holds only the planted entries");
        Assert.IsTrue(planted.All(name => FileProbe.GetKind(Path.Combine(share.Path, name), followLinks: false) == FileKind.Symlink), "each planted entry is still a link");
        Assert.IsEmpty(MaintenanceSamples.OpenToOthers(share.Path), "no file others can read in the share");
        Assert.IsEmpty(MaintenanceSamples.OpenToOthers(outside.Path), "no file others can read outside");
        Assert.IsEmpty(MaintenanceSamples.OpenToOthers(storage.Path), "no file others can read in the storage directory");
        Assert.AreEqual("ok", await MaintenanceSamples.IntegrityAsync(saved, TestContext.CancellationToken), "the bytes of the open file pass the integrity check");
        Assert.AreEqual(MaintenanceSamples.ManyRecords.ToString(CultureInfo.InvariantCulture), await MaintenanceSamples.ScalarAsync(saved, CountRecords, TestContext.CancellationToken), "the open file holds the records");
    }

    /// <summary>
    /// The staging file and its <c>-journal</c> are gone after a passed copy, a failed check and a cancel from the copy, and a stale regular staging file is replaced; a link at the staging name is neither followed nor removed.
    /// </summary>
    /// <param name="scenario">The scenario</param>
    /// <param name="expected">The expected outcome: a <see cref="BackupCopyOutcome"/>, <c>canceled</c> or <c>store error</c></param>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC4")]
    [DataRow("passed", "Passed")]
    [DataRow("check failed", "CheckFailed")]
    [DataRow("canceled", "canceled")]
    [DataRow("stale files", "Passed")]
    [DataRow(StagingLink, "store error")]
    public async Task SqliteStoreCopyToRemovesStagingFile(string scenario, string expected)
    {
        // Arrange
        using var storage = new TempDirectory();
        using var share = new TempDirectory();
        using var outside = new TempDirectory();
        var outsideFile = Path.Combine(outside.Path, Outside);

        await File.WriteAllTextAsync(outsideFile, Outside, TestContext.CancellationToken);
        await PrepareCopyAsync(storage.Path, outsideFile, scenario);

        await using var store = await SqliteStore.OpenAsync(storage.Path, TestContext.CancellationToken);
        using var source = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);

        await MaintenanceSamples.WriteRecordsAsync(store, MaintenanceSamples.ManyRecords, TestContext.CancellationToken);

        store.CopyStepTaken = scenario == "canceled" ? source.Cancel : null;

        await using var target = MaintenanceSamples.CreateTarget(Path.Combine(share.Path, TemporaryName));

        // Act
        var outcome = await OutcomeAsync(() => Task.Run(() => store.CopyToAsync(target, source.Token), TestContext.CancellationToken));

        store.CopyStepTaken = null;

        // Assert
        Assert.AreEqual(expected, outcome, $"outcome of the copy ({scenario})");
        Assert.AreEqual(Outside, await File.ReadAllTextAsync(outsideFile, TestContext.CancellationToken), "the file outside is never written");
        AssertStaging(storage.Path, scenario == StagingLink);
    }

    /// <summary>
    /// Without a running copy, a stale regular staging file and its <c>-journal</c> are removed; a link or a directory in their place is neither followed nor removed and fails, and other files are never touched.
    /// </summary>
    /// <param name="layout">The entries in place of the staging file</param>
    /// <param name="fails">Whether the removal fails</param>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC4")]
    [DataRow("none", false)]
    [DataRow("regular", false)]
    [DataRow("journal only", false)]
    [DataRow(StagingLink, true)]
    [DataRow(JournalLink, true)]
    [DataRow("directory", true)]
    public async Task SqliteStoreRemoveStaleStagingRemovesRegularFilesNotLinks(string layout, bool fails)
    {
        // Arrange
        using var storage = new TempDirectory();
        using var outside = new TempDirectory();
        var outsideFile = Path.Combine(outside.Path, Outside);
        var staging = Path.Combine(storage.Path, MaintenanceSamples.BackupStaging);
        var journal = staging + MaintenanceSamples.JournalSuffix;
        string[] others = [$"{MaintenanceSamples.BackupStaging}.old", MaintenanceSamples.CompactStaging, "vandox-20261201T200000Z.db"];

        await File.WriteAllTextAsync(outsideFile, Outside, TestContext.CancellationToken);

        await using var store = await SqliteStore.OpenAsync(storage.Path, TestContext.CancellationToken);

        foreach (var other in others)
        {
            await File.WriteAllTextAsync(Path.Combine(storage.Path, other), other, TestContext.CancellationToken);
        }

        await PlantStagingAsync(staging, outsideFile, layout);

        // Act
        var failure = Catch(store.RemoveStaleStaging);

        // Assert
        Assert.AreEqual(fails, failure is StoreException, $"a store error for {layout}");
        Assert.IsTrue(fails || failure is null, $"no error for {layout}");
        Assert.AreEqual(Outside, await File.ReadAllTextAsync(outsideFile, TestContext.CancellationToken), "the file outside is never written or removed");
        Assert.IsTrue(others.All(other => File.Exists(Path.Combine(storage.Path, other))), "other files stay");
        Assert.IsTrue(layout == JournalLink || ExpectedStaging(layout) == FileProbe.GetKind(staging, followLinks: false), $"the staging entry after {layout}");
        Assert.AreEqual(layout == JournalLink ? FileKind.Symlink : FileKind.Missing, FileProbe.GetKind(journal, followLinks: false), "the journal entry");
    }

    /// <summary>
    /// A restored copy opens with the data of its time, and an agent batch numbered past its highest stored number opens a <c>sequence_missing</c> gap over the numbers acknowledged after the backup.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC2")]
    public async Task SqliteStoreRestoredCopyOpensWithItsDataAndOpensSequenceGap()
    {
        // Arrange
        using var restored = new TempDirectory();
        var path = Path.Combine(restored.Path, StorageLimits.FileName);

        await BackupAndRestoreAsync(path);

        // Act
        await using var store = await SqliteStore.OpenAsync(restored.Path, TestContext.CancellationToken);
        var highest = await MaintenanceSamples.ScalarAsync(path, "SELECT max(seq) FROM records", TestContext.CancellationToken);

        await store.WriteBatchAsync(TimelineSamples.Run(15, 1, Samples.Base.AddSeconds(130)), TestContext.CancellationToken);

        var gaps = await TimelineSamples.GapsOfAsync(store, TimelineSamples.AgentId, string.Empty, TestContext.CancellationToken);

        // Assert
        Assert.AreEqual("10", highest, "the restored database holds the records of the backup's time only");
        Assert.AreEqual("11", await MaintenanceSamples.ScalarAsync(path, CountRecords, TestContext.CancellationToken), "the ten records of the backup and the new one");
        Assert.AreSequenceEqual(["11-14 open sequence_missing"], TimelineSamples.SequenceGaps(gaps), "the numbers acknowledged after the backup open a gap");
    }

    /// <summary>
    /// A restored copy of an older schema (version 17) is migrated when the store opens it and keeps its data.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC2")]
    public async Task SqliteStoreRestoredOlderCopyMigrates()
    {
        // Arrange
        using var restored = new TempDirectory();
        var path = Path.Combine(restored.Path, StorageLimits.FileName);

        await BackupAndRestoreAsync(path);
        await MaintenanceSamples.ExecuteAsync(path, $"{RetentionSamples.UndoStepEighteen}; UPDATE meta SET value = '17' WHERE key = 'schema_version'", TestContext.CancellationToken);

        // Act
        await using var store = await SqliteStore.OpenAsync(restored.Path, TestContext.CancellationToken);

        await store.PingAsync(TestContext.CancellationToken);

        // Assert
        Assert.AreEqual(StorageLimits.SchemaVersion.ToString(CultureInfo.InvariantCulture), await MaintenanceSamples.ScalarAsync(path, "SELECT value FROM meta WHERE key = 'schema_version'", TestContext.CancellationToken), "schema version after the migration");
        Assert.AreEqual("1", await MaintenanceSamples.ScalarAsync(path, "SELECT count(*) FROM sqlite_master WHERE name = 'records_mariadb_status'", TestContext.CancellationToken), "the step of version 18 ran");
        Assert.AreEqual("10", await MaintenanceSamples.ScalarAsync(path, CountRecords, TestContext.CancellationToken), "the records of the backup are kept");
    }

    /// <summary>
    /// A vacuum step releases exactly the free pages it reports, at most the pages asked for, and after a completed checkpoint the file is shorter by at least the released pages and the <c>-wal</c> is empty.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC6")]
    public async Task SqliteStoreVacuumStepReleasesPagesAndCheckpointTruncates()
    {
        // Arrange
        using var storage = new TempDirectory();
        var path = Path.Combine(storage.Path, StorageLimits.FileName);
        await using var store = await SqliteStore.OpenAsync(storage.Path, TestContext.CancellationToken);

        await MaintenanceSamples.WriteRecordsAsync(store, 10, TestContext.CancellationToken);
        await MaintenanceSamples.FreePagesAsync(path, 600, TestContext.CancellationToken);
        await MaintenanceSamples.ExecuteAsync(path, "PRAGMA wal_checkpoint(TRUNCATE)", TestContext.CancellationToken);

        var state = await store.VacuumStateAsync(TestContext.CancellationToken);
        var freeBefore = await FreelistAsync(path);
        var lengthBefore = new FileInfo(path).Length;

        // Act
        var first = await store.VacuumStepAsync(100, TestContext.CancellationToken);
        var freeBetween = await FreelistAsync(path);
        var second = await store.VacuumStepAsync(StorageLimits.MaxVacuumStepPages, TestContext.CancellationToken);
        var freeAfter = await FreelistAsync(path);
        var completed = await store.CheckpointAsync(TestContext.CancellationToken);
        var lengthAfter = new FileInfo(path).Length;

        // Assert
        Assert.IsTrue(state.Incremental, "the new database is in incremental vacuum mode");
        Assert.AreEqual(freeBefore, state.FreePages, "the state reports the free pages");
        Assert.AreEqual(4096L, state.PageSize, "the state reports the page size");
        Assert.IsGreaterThan(100L + 1, freeBefore, "the dropped table left more free pages than the first step asks for");
        Assert.AreEqual(100L, first, "the first step releases the pages asked for");
        Assert.AreEqual(freeBefore - freeBetween, first, "the first step reports the pages it released");
        Assert.AreEqual(freeBetween, second, "the second step releases the rest, fewer than asked for");
        Assert.AreEqual(0L, freeAfter, "no free page is left");
        Assert.IsTrue(completed, "the checkpoint completes without a reader");
        Assert.IsGreaterThanOrEqualTo((first + second) * state.PageSize, lengthBefore - lengthAfter, "the file is shorter by at least the released pages");
        Assert.AreEqual(0L, new FileInfo($"{path}-wal").Length, "the -wal is empty after the checkpoint");
    }

    /// <summary>
    /// A checkpoint reports busy while a reader holds an older snapshot and keeps the <c>-wal</c>; once the reader is done, it completes and empties the <c>-wal</c>.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC6")]
    public async Task SqliteStoreCheckpointReportsBusyWithoutWaitingForReader()
    {
        // Arrange
        using var storage = new TempDirectory();
        var path = Path.Combine(storage.Path, StorageLimits.FileName);
        await using var store = await SqliteStore.OpenAsync(storage.Path, TestContext.CancellationToken);

        await MaintenanceSamples.WriteRecordsAsync(store, 10, TestContext.CancellationToken);

        bool busy;

        await using (var reader = new SqliteConnection($"Data Source={path};Pooling=False"))
        {
            await reader.OpenAsync(TestContext.CancellationToken);

            using var transaction = reader.BeginTransaction(deferred: true);
            using var command = reader.CreateCommand();

            command.Transaction = transaction;
            command.CommandText = CountRecords;
            await command.ExecuteScalarAsync(TestContext.CancellationToken);
            await store.WriteBatchAsync(TimelineSamples.Run(11, 1, Samples.Base.AddHours(2)), TestContext.CancellationToken);

            // Act
            busy = await store.CheckpointAsync(TestContext.CancellationToken) == false;
        }

        var walWhileBusy = new FileInfo($"{path}-wal").Length;
        var completed = await store.CheckpointAsync(TestContext.CancellationToken);

        // Assert
        Assert.IsTrue(busy, "the checkpoint does not complete while a reader holds an older snapshot");
        Assert.IsGreaterThan(0L, walWhileBusy, "the -wal is kept while the checkpoint is busy");
        Assert.IsTrue(completed, "the checkpoint completes once the reader is done");
        Assert.AreEqual(0L, new FileInfo($"{path}-wal").Length, "the -wal is empty after the completed checkpoint");
    }

    /// <summary>
    /// The size of the database is the size of <c>vandox.db</c> plus its <c>-wal</c>, and the <c>-wal</c> counts as zero when it is absent.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC4")]
    public async Task SqliteStoreGetDatabaseBytesSumsDatabaseAndWal()
    {
        // Arrange
        using var storage = new TempDirectory();
        var path = Path.Combine(storage.Path, StorageLimits.FileName);
        await using var store = await SqliteStore.OpenAsync(storage.Path, TestContext.CancellationToken);

        await MaintenanceSamples.WriteRecordsAsync(store, 50, TestContext.CancellationToken);

        var walBytes = new FileInfo($"{path}-wal").Length;
        var fileBytes = new FileInfo(path).Length;

        // Act
        var withWal = store.GetDatabaseBytes();

        File.Delete($"{path}-wal");

        var withoutWal = store.GetDatabaseBytes();

        // Assert
        Assert.IsGreaterThan(0L, walBytes, "the written batch is in the -wal");
        Assert.AreEqual(fileBytes + walBytes, withWal, "the file and its -wal");
        Assert.AreEqual(fileBytes, withoutWal, "the file alone when the -wal is absent");
    }

    /// <summary>
    /// When the target holds more bytes than the staging file, the copy ends in an I/O error that names the two lengths, and the staging file is removed.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC4")]
    public async Task SqliteStoreCopyToFailsWhenTargetLengthDiffers()
    {
        // Arrange
        using var storage = new TempDirectory();
        using var share = new TempDirectory();
        await using var store = await SqliteStore.OpenAsync(storage.Path, TestContext.CancellationToken);

        await MaintenanceSamples.WriteRecordsAsync(store, 50, TestContext.CancellationToken);

        await using var target = MaintenanceSamples.CreateTarget(Path.Combine(share.Path, TemporaryName));

        // A copy of 50 records is well below 4 MiB, so the zeros the target holds before the copy outlast it.
        target.SetLength(4L * 1024 * 1024);

        // Act
        var failure = await Assert.ThrowsExactlyAsync<IOException>(() => store.CopyToAsync(target, TestContext.CancellationToken), "a target longer than the copy is refused");

        // Assert
        Assert.StartsWith("the copy is 4194304 bytes, the staging file ", failure.Message, "the message names the lengths");
        AssertStaging(storage.Path, linkPlanted: false);
    }

    /// <summary>
    /// A target on a full volume fails the copy with the target's own <see cref="IOException"/>, its errno <c>ENOSPC</c> (28) intact and not wrapped in a
    /// store error, and the staging file and its journal are removed.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC4")]
    public async Task SqliteStoreCopyToPassesFullTargetErrorUnwrapped()
    {
        // Arrange
        using var storage = new TempDirectory();
        await using var store = await SqliteStore.OpenAsync(storage.Path, TestContext.CancellationToken);

        await MaintenanceSamples.WriteRecordsAsync(store, 50, TestContext.CancellationToken);

        await using var target = new FileStream("/dev/full", FileMode.Open, FileAccess.Write);

        // Act
        var failure = await Assert.ThrowsExactlyAsync<IOException>(() => store.CopyToAsync(target, TestContext.CancellationToken), "the error of the full target, not a store error");

        // Assert
        Assert.AreEqual(28, failure.HResult, "the errno ENOSPC");
        AssertStaging(storage.Path, linkPlanted: false);
    }

    /// <summary>
    /// A vacuum step that cannot get the write lock within the busy timeout fails as a store error with <see cref="StoreException.IsBusy"/>.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC6")]
    public async Task SqliteStoreVacuumStepFailsAsBusyWhileAnotherWriterHoldsLock()
    {
        // Arrange
        using var storage = new TempDirectory();
        var path = Path.Combine(storage.Path, StorageLimits.FileName);
        await using var store = await SqliteStore.OpenAsync(storage.Path, TestContext.CancellationToken);

        await MaintenanceSamples.WriteRecordsAsync(store, 10, TestContext.CancellationToken);

        await using var holder = new SqliteConnection($"Data Source={path};Pooling=False");

        await holder.OpenAsync(TestContext.CancellationToken);

        using var begin = holder.CreateCommand();

        begin.CommandText = "BEGIN IMMEDIATE";
        await begin.ExecuteNonQueryAsync(TestContext.CancellationToken);

        // Act
        var failure = await Assert.ThrowsExactlyAsync<StoreException>(() => store.VacuumStepAsync(10, TestContext.CancellationToken), "the step cannot write while the lock is held");

        // Assert
        Assert.IsTrue(failure.IsBusy, "the failure is a busy database");
        Assert.StartsWith("store: vacuum: ", failure.Message, "the message names the operation");
    }

    /// <summary>
    /// Returns the kind of the staging entry a removal leaves for a layout.
    /// </summary>
    /// <param name="layout">The layout</param>
    /// <returns>The kind</returns>
    private static FileKind ExpectedStaging(string layout)
    {
        return layout switch
               {
                   StagingLink => FileKind.Symlink,
                   "directory" => FileKind.Directory,
                   _ => FileKind.Missing
               };
    }

    /// <summary>
    /// Runs a copy and describes how it ended.
    /// </summary>
    /// <param name="copy">Starts the copy</param>
    /// <returns>A task that returns the outcome, <c>canceled</c> or <c>store error</c></returns>
    private static async Task<string> OutcomeAsync(Func<Task<BackupCopyOutcome>> copy)
    {
        try
        {
            return (await copy()).ToString();
        }
        catch (OperationCanceledException)
        {
            return "canceled";
        }
        catch (StoreException)
        {
            return "store error";
        }
    }

    /// <summary>
    /// Runs an action and returns the exception it threw.
    /// </summary>
    /// <param name="action">The action</param>
    /// <returns>The exception, or <c>null</c></returns>
    private static Exception? Catch(Action action)
    {
        try
        {
            action();

            return null;
        }
        catch (Exception exception) when (exception is StoreException or IOException or UnauthorizedAccessException)
        {
            return exception;
        }
    }

    /// <summary>
    /// Asserts that the staging file and its journal are gone, or that a planted link at the staging name stays.
    /// </summary>
    /// <param name="directory">The storage directory</param>
    /// <param name="linkPlanted">Whether a link was planted at the staging name</param>
    private static void AssertStaging(string directory, bool linkPlanted)
    {
        var staging = Path.Combine(directory, MaintenanceSamples.BackupStaging);

        Assert.AreEqual(linkPlanted ? FileKind.Symlink : FileKind.Missing, FileProbe.GetKind(staging, followLinks: false), "the staging entry");
        Assert.AreEqual(FileKind.Missing, FileProbe.GetKind(staging + MaintenanceSamples.JournalSuffix, followLinks: false), "the journal of the staging file");
    }

    /// <summary>
    /// Writes a store with ten agent records, copies it, stores four more records acknowledged after the copy, and puts the copy in place of the database of another directory with mode 0600.
    /// </summary>
    /// <param name="restoredPath">The path of the restored database file</param>
    /// <returns>A task that completes when the copy is in place</returns>
    private async Task BackupAndRestoreAsync(string restoredPath)
    {
        using var storage = new TempDirectory();
        using var share = new TempDirectory();
        var backup = Path.Combine(share.Path, "vandox-20261001T100100Z.db");

        await using (var store = await SqliteStore.OpenAsync(storage.Path, TestContext.CancellationToken))
        {
            await store.WriteBatchAsync(TimelineSamples.Run(1, 10, Samples.Base.AddSeconds(60)), TestContext.CancellationToken);

            await using (var target = MaintenanceSamples.CreateTarget(backup))
            {
                Assert.AreEqual(BackupCopyOutcome.Passed, await store.CopyToAsync(target, TestContext.CancellationToken), "the backup passes its check");
            }

            await store.WriteBatchAsync(TimelineSamples.Run(11, 4, Samples.Base.AddSeconds(120)), TestContext.CancellationToken);
        }

        File.Copy(backup, restoredPath);
        File.SetUnixFileMode(restoredPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }

    /// <summary>
    /// Prepares the storage directory of a copy scenario before the store opens it.
    /// </summary>
    /// <param name="directory">The storage directory</param>
    /// <param name="outsideFile">A file outside the storage directory a link may point to</param>
    /// <param name="scenario">The scenario</param>
    /// <returns>A task that completes when the directory is prepared</returns>
    private async Task PrepareCopyAsync(string directory, string outsideFile, string scenario)
    {
        var staging = Path.Combine(directory, MaintenanceSamples.BackupStaging);

        switch (scenario)
        {
            case "check failed":
                {
                    await using (var store = await SqliteStore.OpenAsync(directory, TestContext.CancellationToken))
                    {
                        await store.PingAsync(TestContext.CancellationToken);
                    }

                    SqliteConnection.ClearAllPools();
                    await MaintenanceSamples.BreakIntegrityAsync(Path.Combine(directory, StorageLimits.FileName), TestContext.CancellationToken);
                }
                break;

            case "stale files":
                {
                    await File.WriteAllTextAsync(staging, "stale", TestContext.CancellationToken);
                    await File.WriteAllTextAsync(staging + MaintenanceSamples.JournalSuffix, "stale", TestContext.CancellationToken);
                }
                break;

            case StagingLink:
                {
                    File.CreateSymbolicLink(staging, outsideFile);
                }
                break;
        }
    }

    /// <summary>
    /// Plants entries in place of the staging file and its journal.
    /// </summary>
    /// <param name="staging">The path of the staging file</param>
    /// <param name="outsideFile">A file outside the storage directory a link points to</param>
    /// <param name="layout">The layout</param>
    /// <returns>A task that completes when the entries exist</returns>
    private async Task PlantStagingAsync(string staging, string outsideFile, string layout)
    {
        var journal = staging + MaintenanceSamples.JournalSuffix;

        switch (layout)
        {
            case "regular":
                {
                    await File.WriteAllTextAsync(staging, "stale", TestContext.CancellationToken);
                    await File.WriteAllTextAsync(journal, "stale", TestContext.CancellationToken);
                }
                break;

            case "journal only":
                {
                    await File.WriteAllTextAsync(journal, "stale", TestContext.CancellationToken);
                }
                break;

            case StagingLink:
                {
                    File.CreateSymbolicLink(staging, outsideFile);
                }
                break;

            case JournalLink:
                {
                    await File.WriteAllTextAsync(staging, "stale", TestContext.CancellationToken);
                    File.CreateSymbolicLink(journal, outsideFile);
                }
                break;

            case "directory":
                {
                    Directory.CreateDirectory(staging);
                }
                break;
        }
    }

    /// <summary>
    /// Reads the number of free pages of the database file.
    /// </summary>
    /// <param name="path">The database file</param>
    /// <returns>A task that returns the number</returns>
    private async Task<long> FreelistAsync(string path)
    {
        return long.Parse(await MaintenanceSamples.ScalarAsync(path, "PRAGMA freelist_count", TestContext.CancellationToken), CultureInfo.InvariantCulture);
    }

    #endregion // Methods
}